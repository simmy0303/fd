#!/usr/bin/env bash
# Repeatable, authenticated API demo (ledger in SQL Server via EF Core; sign-in via ASP.NET Core Identity).
# Start SQL Server (docker compose up -d) and the API first (see README), ideally with
#   LEDGER_FAULT_SENTINEL=$PWD/data/FAIL_WRITES   (enables step 5, the forced write-failure check)
# then run:  ./scripts/demo.sh [base-url]
set -euo pipefail
API="${1:-http://127.0.0.1:5080}"
HERE="$(cd "$(dirname "$0")" && pwd)"
SENTINEL="${LEDGER_FAULT_SENTINEL:-$HERE/../data/FAIL_WRITES}"
command -v python3 >/dev/null || { echo "python3 is required"; exit 1; }
JARS="$(mktemp -d)"; trap 'rm -rf "$JARS"; rm -f "$SENTINEL"' EXIT

req()  { local who=$1 method=$2 path=$3 body=${4:-}; curl -s -b "$JARS/$who" -c "$JARS/$who" -X "$method" "$API$path" -H 'content-type: application/json' ${body:+-d "$body"}; }
code() { local who=$1 method=$2 path=$3 body=${4:-}; curl -s -o /dev/null -w '%{http_code}' -b "$JARS/$who" -c "$JARS/$who" -X "$method" "$API$path" -H 'content-type: application/json' ${body:+-d "$body"}; }
login() { local body; body=$(printf '{"username":"%s","password":"%s-demo-2026"}' "$1" "$1"); [ "$(code "$1" POST /api/auth/login "$body")" = 200 ] || { echo "login $1 failed"; exit 1; }; }
py()   { python3 -c "import json,sys; d=json.load(sys.stdin); $1"; }
expect() { [ "$1" = "$2" ] && echo "  ✓ $3 ($1)" || { echo "  ✗ $3: got $1, expected $2"; exit 1; }; }
balance() { req asha GET /api/customers/asha | py "print(int(d['balance']))"; }

echo "### 0. Sign in (fictional demo accounts) and reset the demo ledger"
login admin; login asha; login ravi; login meera
req admin POST /api/admin/demo/reset | py "print('  business date', d['date'])"

echo; echo "### 1. Access control is enforced on the server"
expect "$(code anon GET /api/customers/asha)" 401 "signed-out request to Asha's account"
expect "$(code asha GET /api/customers/ravi)" 403 "Asha reading Ravi's account"
expect "$(code asha POST /api/customers/ravi/plan '{"maxLockMonths":12}')" 403 "Asha planning for Ravi"
expect "$(code asha POST /api/admin/rates '{"changes":[{"productCode":"FD-6M","annualRate":0.09}]}')" 403 "Asha publishing rates"
expect "$(code asha POST /api/admin/clock/advance '{"days":1}')" 403 "Asha advancing the clock"

echo; echo "### 2. Asha, 24-month max lock-up, default buffer"
req asha POST /api/customers/asha/plan '{"maxLockMonths":24}' | tee "$JARS/plan1.json" | python3 "$HERE/show_plan.py"

echo; echo "### 3. Challenge: Asha adds School admission ₹3,00,000 on 1 Aug 2026 → recompute"
req asha POST /api/customers/asha/plan '{"maxLockMonths":24,"extraExpenses":[{"date":"2026-08-01","amount":300000,"label":"School admission"}]}' | tee "$JARS/plan2.json" | python3 "$HERE/show_plan.py"
python3 "$HERE/show_plan.py" --diff "$JARS/plan1.json" "$JARS/plan2.json"
echo; echo "    …and raises her minimum buffer to ₹1,50,000 → recompute"
req asha POST /api/customers/asha/plan '{"maxLockMonths":24,"minBuffer":150000}' | tee "$JARS/plan3.json" | python3 "$HERE/show_plan.py"
python3 "$HERE/show_plan.py" --diff "$JARS/plan1.json" "$JARS/plan3.json"

echo; echo "### 4. Ravi keeps everything liquid; Meera gets the separate sparse-history rule"
req ravi POST /api/customers/ravi/plan '{"maxLockMonths":12}' | python3 "$HERE/show_plan.py"
req meera POST /api/customers/meera/plan '{"maxLockMonths":12}' | python3 "$HERE/show_plan.py"

echo; echo "### 5. Book Asha's recommended school-fee plan in ONE confirmation (both deposits, all-or-nothing)"
LEGS=$(py "import json as j; print(j.dumps([{'productCode':x['productCode'],'amount':x['amount']} for x in d['plan']['preferred']['deposits']]))" < "$JARS/plan2.json")
PLANV=$(py "print(d['rateCardVersion'])" < "$JARS/plan2.json")
QUOTE=$(req asha POST /api/customers/asha/deposits/quote-plan "{\"legs\":$LEGS,\"planRateCardVersion\":$PLANV}")
QID=$(echo "$QUOTE" | py "print(d['quoteId'])")
echo "$QUOTE" | py "print(f\"  plan quote {d['quoteId']} (rate card v{d['rateCardVersion']}): \" + ' + '.join(f\"{l['amount']:,.0f} {l['productCode']} at {l['annualRate']*100:.2f}% → {l['maturityAmount']:,.2f} on {l['maturityDate']}\" for l in d['legs']) + f\"; moves {d['totalAmount']:,.0f}, savings after {d['balanceAfter']:,.0f}\")"
BODY1="{\"quoteId\":\"$QID\",\"confirm\":false}"
expect "$(code asha POST /api/customers/asha/deposits/confirm "$BODY1")" 400 "confirm without explicit consent"
B0=$(balance)
mkdir -p "$(dirname "$SENTINEL")"; touch "$SENTINEL"
FAILED=$(code asha POST /api/customers/asha/deposits/confirm "{\"quoteId\":\"$QID\",\"confirm\":true}")
rm -f "$SENTINEL"
if [ "$FAILED" = 503 ]; then
  echo "  ✓ forced write failure just before COMMIT → HTTP 503, SQL Server transaction rolled back"
  expect "$(balance)" "$B0" "balance unchanged after failed write"
  expect "$(req asha GET /api/customers/asha | py "print(len(d['deposits']))")" 0 "neither deposit created after failed write"
else
  echo "  (fault injection not enabled on the server: start it with LEDGER_FAULT_SENTINEL=$SENTINEL to run this check; got $FAILED)"
fi
req asha POST /api/customers/asha/deposits/confirm "{\"quoteId\":\"$QID\",\"confirm\":true}" | tee "$JARS/booking.json" | py "print('  booked ' + ' + '.join(f\"{x['id']} {x['productCode']} {x['principal']:,.0f} at {x['annualRate']*100:.2f}% (pays {x['maturityAmount']:,.2f} on {x['maturityDate']})\" for x in d['deposits']) + f\"; debited {d['totalDebited']:,.0f}\")"
FD=$(py "print([x['id'] for x in d['deposits'] if x['productCode']=='FD-6M'][0])" < "$JARS/booking.json")
PAYOUT=$(py "print([x['maturityAmount'] for x in d['deposits'] if x['productCode']=='FD-6M'][0])" < "$JARS/booking.json")
TOTAL=$(py "print(int(d['totalDebited']))" < "$JARS/booking.json")
BODY6="{\"quoteId\":\"$QID\",\"confirm\":true}"
expect "$(req asha POST /api/customers/asha/deposits/confirm "$BODY6" | py "print(','.join(x['id'] for x in d['deposits']))")" "$(py "print(','.join(x['id'] for x in d['deposits']))" < "$JARS/booking.json")" "repeat confirmation returns the same two deposits"
expect "$(balance)" "$((B0 - TOTAL))" "debited exactly once"

echo; echo "### 6. Admin publishes a new 6-month rate: open quotes are withdrawn, stale plans are refused, booked terms are kept"
OPEN=$(req asha POST /api/customers/asha/deposits/quote '{"productCode":"FD-6M","amount":50000}' | py "print(d['quoteId'])")
req admin POST /api/admin/rates '{"changes":[{"productCode":"FD-6M","annualRate":0.07}]}' | py "print(f\"  published rate card v{d['card']['version']}: changed {d['changedProducts']}, withdrew {d['invalidatedQuotes']} open quote(s)\")"
BODY2="{\"quoteId\":\"$OPEN\",\"confirm\":true}"
expect "$(code asha POST /api/customers/asha/deposits/confirm "$BODY2")" 409 "withdrawn 6M quote can no longer be confirmed"
BODY3="{\"legs\":[{\"productCode\":\"FD-6M\",\"amount\":50000}],\"planRateCardVersion\":$PLANV}"
expect "$(code asha POST /api/customers/asha/deposits/quote-plan "$BODY3")" 409 "booking from a plan computed on the old rate card is refused (recompute first)"
req asha POST /api/customers/asha/deposits/quote '{"productCode":"FD-6M","amount":50000}' | py "print(f\"  new quote: {d['legs'][0]['annualRate']*100:.2f}% on rate card v{d['rateCardVersion']}\")"
req asha GET /api/customers/asha/deposits | py "x=[z for z in d if z['id']=='$FD'][0]; print(f\"  booked {x['id']} still {x['annualRate']*100:.2f}% (card v{x['rateCardVersion']}), pays {x['maturityAmount']:,.2f}\")"

echo; echo "### 7. Admin advances 182 days: .NET settles the 6-month deposit once"
req admin POST /api/admin/clock/advance '{"days":182}' | py "print('  date', d['date']); [print(f\"  paid {p['deposit']['id']} → {p['customerId']}: {p['deposit']['maturityAmount']:,.2f}\") for p in d['payouts']]"
expect "$(req admin POST /api/admin/settle | py "print(len(d['payouts']))")" 0 "settling again pays nothing"
expect "$(req asha GET /api/customers/asha/statement | py "print(sum(1 for t in d['transactions'] if t['description'].startswith('FD MATURITY')))")" 1 "exactly one maturity credit"
req asha GET /api/customers/asha | py "print(f\"  Asha's savings balance now {d['balance']:,.2f} (payout {float('$PAYOUT'):,.2f} on the original 6.40% terms; FD-24M still active until 2028)\")"

echo; echo "### 8. Savings: cash deposit and withdrawal (balance-checked, logged)"
B1=$(balance)
req asha POST /api/customers/asha/cash/deposit '{"amount":25000,"description":"Bonus cheque"}' | py "print(f\"  deposited {d['amount']:,.2f} → balance {d['balanceAfter']:,.2f}\")"
WD='{"amount":10000,"requestId":"demo-withdraw-1"}'
req asha POST /api/customers/asha/cash/withdraw "$WD" | py "print(f\"  withdrew {-d['amount']:,.2f} → balance {d['balanceAfter']:,.2f}\")"
B0=$(balance)
expect "$(req asha POST /api/customers/asha/cash/withdraw "$WD" | py "print(d['replayed'])")" True "retried withdrawal (same requestId) answered, not applied twice"
expect "$(balance)" "$B0" "balance unchanged by the retry"
expect "$(code asha POST /api/customers/asha/cash/withdraw '{"amount":999999}')" 409 "withdrawal above the balance refused"
expect "$(balance)" "$((B1 + 15000))" "balance moved by exactly +25,000 − 10,000"

echo; echo "### 9. Premature withdrawal of the FD-24M: penalised payout, previewed then confirmed"
FD24=$(py "print([x['id'] for x in d['deposits'] if x['productCode']=='FD-24M'][0])" < "$JARS/booking.json")
PREVIEW=$(req asha GET "/api/customers/asha/deposits/$FD24/break")
echo "$PREVIEW" | py "print(f\"  {d['depositId']}: {d['daysHeld']} days held, {d['effectiveRate']*100:.2f}% instead of {d['contractRate']*100:.2f}% → pays {d['payout']:,.2f} (gives up {d['interestForgone']:,.2f})\")"
PAY=$(echo "$PREVIEW" | py "print(d['payout'])")
BODY4="{\"confirm\":false,\"expectedPayout\":$PAY}"
expect "$(code asha POST "/api/customers/asha/deposits/$FD24/break" "$BODY4")" 400 "early withdrawal without explicit consent"
req asha POST "/api/customers/asha/deposits/$FD24/break" "{\"confirm\":true,\"expectedPayout\":$PAY}" | py "print(f\"  {d['deposit']['id']} {d['deposit']['status']}: credited {d['payout']:,.2f}, balance {d['balanceAfter']:,.2f}\")"
BODY5="{\"confirm\":true,\"expectedPayout\":$PAY}"
expect "$(code asha POST "/api/customers/asha/deposits/$FD24/break" "$BODY5")" 409 "second early withdrawal refused"

echo; echo "### 10. Admin: end-of-day job, savings interest, total deposits report (SQL in sql/)"
req admin POST /api/admin/jobs/end-of-day | py "print(f\"  end-of-day {d['businessDate']}: {len(d['payouts'])} payouts, {d['accrualRows']} new accrual rows (already up to date)\")"
req admin GET /api/admin/jobs | py "[print(f\"  run #{j['id']} {j['trigger']:<13} date {j['businessDate']}: paid {j['maturitiesPaid']}, accrual rows {j['accrualRows']}, interest credits {j['interestCredits']} ({j['interestCredited']:,.2f})\") for j in reversed(d)]"
req admin GET /api/admin/report | py "t=d['totals']; print(f\"  as of {d['asOf']}: total deposits {t['totalDeposits']:,.2f} = savings {t['savingsBalance']:,.2f} + {t['activeFdCount']} active FDs {t['activeFdPrincipal']:,.2f}; savings interest credited {t['savingsInterestCredited']:,.2f}\"); [print(f\"    {c['name']:<11} savings {c['savingsBalance']:>12,.2f}  FDs {c['activeFdCount']}  total {c['totalDeposits']:>12,.2f}\") for c in d['customers']]"
expect "$(req admin GET '/api/admin/deposits?status=Closed' | py "print(sum(1 for x in d if x['computedMaturityValue']==x['storedMaturityValue']))")" 1 "SQL maturity value equals the booked value"

echo; echo "### 11. Sign out"
code asha POST /api/auth/logout >/dev/null
expect "$(code asha GET /api/customers/asha)" 401 "request after sign-out"
echo; echo "Demo complete."
