"""Pretty-prints a plan response, or (--diff a b) explains the change using only planner-returned values."""
import json, sys

def inr(x): return f"₹{x:,.0f}"
def pct(p): return f"{p*100:.1f}%"
def shape(o): return " + ".join(f"{inr(d['amount'])} {d['productCode']} (matures {d['maturityDate']})" for d in o['deposits']) or "keep everything liquid"

if len(sys.argv) > 1 and sys.argv[1] == "--diff":
    a = json.load(open(sys.argv[2]))['plan']; b = json.load(open(sys.argv[3]))['plan']
    pa, pb = a['preferred'], b['preferred']
    print(f"  WHAT CHANGED: locked {inr(pa['lockedAmount'])} → {inr(pb['lockedAmount'])}; interest {inr(pa['expectedGrossInterest'])} → {inr(pb['expectedGrossInterest'])}; "
          f"risk {pct(pa['shortfallProbability'])} → {pct(pb['shortfallProbability'])}")
    print(f"  STRUCTURE: {shape(pa)}  →  {shape(pb)}")
    print(f"  WHY: {b['binding']['title']}: {b['binding']['detail']}")
    for d in b['drivers']:
        if d['code'] == 'declared-expense': print(f"  ALSO: {d['detail']}")
    sys.exit()

r = json.load(sys.stdin); p = r["plan"]
eff = p['allowedShortfallProbability']
note = f"  effective search limit={pct(eff)} (staying liquid already ~{pct(p['allLiquid']['shortfallProbability'])})" if eff > p['riskTolerance'] + 1e-9 else ""
rule = "  [separate sparse-history rule: tolerance not applied, risk not estimated]" if p['method'] == 'fallback-rule' else ""
print(f"  method={p['method']}  balance={inr(p['liquidBalance'])}  buffer={inr(p['minBuffer'])}  requested tolerance={pct(p['riskTolerance'])}{note}{rule}")
for k in ['preferred', 'alternative', 'baseline', 'allLiquid']:
    o = p.get(k)
    if o: print(f"  {o['label']:<46} {shape(o):<70} interest {inr(o['expectedGrossInterest']):>10}  est. dip risk {'n/a' if p['method'] == 'fallback-rule' else pct(o['shortfallProbability'])} (simulation)")
print(f"  BINDING: {p['binding']['title']}: {p['binding']['detail']}")
