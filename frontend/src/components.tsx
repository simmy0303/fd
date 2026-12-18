import { useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import type { ApiError, BookingLeg, MaturityInstruction, RateProduct, BreakPreview, CustomerDetail, DepositLeg, FrontierPoint, PlanOption, PlanResult, Quote } from './api'
import { api } from './api'
import { date, money, pct } from './format'

export function PlanCard({ option, tone, fallback, onBook, onBookPlan }: {
  option: PlanOption; tone: 'primary' | 'alt'; fallback: boolean; onBook?: (leg: DepositLeg) => void; onBookPlan?: (o: PlanOption) => void
}) {
  return (
    <section className={`plan-card ${tone}`}>
      <header>
        <span className="eyebrow">{option.label}</span>
        <h3>{option.deposits.length === 0 ? 'Keep everything liquid' : `Lock ${money(option.lockedAmount)}`}</h3>
      </header>
      <dl className="kv">
        <div><dt>Stays liquid</dt><dd>{money(option.liquidAfterBooking)}</dd></div>
        <div><dt>Expected interest</dt><dd>{money(option.expectedGrossInterest)}</dd></div>
        <div><dt>Est. chance of dipping below buffer (simulation)</dt><dd className={fallback ? '' : riskClass(option.shortfallProbability)}>{fallback ? 'not estimated' : pct(option.shortfallProbability)}</dd></div>
      </dl>
      {option.deposits.length > 0 && (
        <table className="legs">
          <thead><tr><th>Deposit</th><th>Amount</th><th>Rate</th><th>Matures</th><th>Pays out</th>{onBook && <th />}</tr></thead>
          <tbody>
            {option.deposits.map(d => (
              <tr key={d.productCode}>
                <td>{d.productCode}</td><td>{money(d.amount)}</td><td>{pct(d.annualRate, 2)}</td><td>{date(d.maturityDate)}</td><td>{money(d.maturityAmount)}</td>
                {onBook && <td><button className="small ghost" title="Book only this deposit" onClick={() => onBook(d)}>Only this…</button></td>}
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {onBookPlan && option.deposits.length > 0 && (
        <div className="row"><button onClick={() => onBookPlan(option)}>
          {option.deposits.length > 1 ? `Book this plan (${option.deposits.length} deposits, one confirmation)` : 'Book this plan'}</button></div>
      )}
      <p className="muted small-text">{!fallback ? option.summary : option.key === 'preferred'
        ? 'Rule-based plan: reserve = buffer + planned expenses + 6 × observed monthly outflow × 1.25; one deposit of at most 6 months.'
        : 'Shown for comparison only. With this little history the risk of this option cannot be estimated reliably.'}</p>
    </section>
  )
}

const riskClass = (p: number) => (p >= 0.1 ? 'bad' : p >= 0.05 ? 'warn' : 'ok')

export function CompareTable({ plan }: { plan: PlanResult }) {
  const rows: PlanOption[] = [plan.preferred, plan.alternative, plan.baseline, plan.allLiquid]
    .filter((x): x is PlanOption => !!x)
    .filter((x, i, arr) => arr.findIndex(y => y.key === x.key) === i)
  const fb = plan.method === 'fallback-rule'
  return (
    <table className="compare">
      <thead>
        <tr><th>Option</th><th>Locked</th><th>Liquid</th><th>Expected interest</th><th>Est. dip risk (simulation)</th><th>Avg. worst dip, if it happens</th><th>Typical first dip</th></tr>
      </thead>
      <tbody>
        {rows.map(o => (
          <tr key={o.key} className={o.key === 'preferred' ? 'hl' : ''}>
            <td>{o.label}</td><td>{money(o.lockedAmount)}</td><td>{money(o.liquidAfterBooking)}</td><td>{money(o.expectedGrossInterest)}</td>
            <td className={fb ? '' : riskClass(o.shortfallProbability)}>{fb ? '—' : pct(o.shortfallProbability)}</td>
            <td>{fb || o.shortfallProbability === 0 ? '—' : money(o.expectedDeficitGivenShortfall)}</td>
            <td>{fb ? '—' : date(o.medianFirstShortfallDate)}</td>
          </tr>
        ))}
      </tbody>
    </table>
  )
}

/** Options that sit on the same point (e.g. the pick equals keeping everything liquid) share one marker and label. */
function groupMarks(marks: { o: PlanOption; label: string; cls: string }[]) {
  const groups: { o: PlanOption; label: string; cls: string }[] = []
  for (const m of marks) {
    const same = groups.find(g => Math.abs(g.o.shortfallProbability - m.o.shortfallProbability) < 0.002 && Math.abs(g.o.expectedGrossInterest - m.o.expectedGrossInterest) < 1)
    if (same) { same.label = `${m.label} = ${same.label}`; same.cls = m.cls } else groups.push({ ...m })
  }
  return groups
}

/** Interest vs. shortfall risk across the efficient candidates the planner evaluated. */
export function TradeoffChart({ plan }: { plan: PlanResult }) {
  const W = 460, H = 220, L = 58, R = 12, T = 12, B = 36
  const pts = plan.frontier
  const marks: { o: PlanOption; label: string; cls: string }[] = [
    { o: plan.allLiquid, label: 'Liquid', cls: 'm-liquid' },
    { o: plan.baseline, label: 'Rule', cls: 'm-base' },
    ...(plan.alternative && plan.alternative.key !== 'alternative' ? [{ o: plan.alternative, label: 'Alt', cls: 'm-alt' }] : []),
    { o: plan.preferred, label: 'Pick', cls: 'm-pick' },
  ]
  const all = [...pts.map(p => ({ x: p.shortfallProbability, y: p.expectedGrossInterest })), ...marks.map(m => ({ x: m.o.shortfallProbability, y: m.o.expectedGrossInterest }))]
  const xMax = Math.min(1, Math.max(plan.allowedShortfallProbability * 2.5, ...all.map(a => a.x)) * 1.05) || 0.1
  const yMin = Math.min(...all.map(a => a.y)) * 0.95, yMax = Math.max(...all.map(a => a.y)) * 1.03
  const sx = (x: number) => L + (x / xMax) * (W - L - R)
  const sy = (y: number) => T + (1 - (y - yMin) / (yMax - yMin || 1)) * (H - T - B)
  const line = pts.filter(p => p.shortfallProbability <= xMax).map((p: FrontierPoint, i) => `${i ? 'L' : 'M'}${sx(p.shortfallProbability).toFixed(1)},${sy(p.expectedGrossInterest).toFixed(1)}`).join(' ')
  const xTicks = [0, xMax / 4, xMax / 2, (3 * xMax) / 4, xMax]
  const yTicks = [yMin, (yMin + yMax) / 2, yMax]
  return (
    <svg viewBox={`0 0 ${W} ${H}`} className="chart" role="img" aria-label="Expected interest versus chance of dipping below the buffer">
      <rect x={sx(0)} y={T} width={sx(plan.allowedShortfallProbability) - sx(0)} height={H - T - B} className="feasible" />
      {xTicks.map(t => <g key={t}><line x1={sx(t)} x2={sx(t)} y1={H - B} y2={H - B + 4} className="axis" /><text x={sx(t)} y={H - B + 16} className="tick" textAnchor="middle">{pct(t, 0)}</text></g>)}
      {yTicks.map(t => <g key={t}><line x1={L - 4} x2={L} y1={sy(t)} y2={sy(t)} className="axis" /><text x={L - 7} y={sy(t) + 4} className="tick" textAnchor="end">{money(t)}</text></g>)}
      <line x1={L} x2={W - R} y1={H - B} y2={H - B} className="axis" />
      <line x1={L} x2={L} y1={T} y2={H - B} className="axis" />
      <line x1={sx(plan.allowedShortfallProbability)} x2={sx(plan.allowedShortfallProbability)} y1={T} y2={H - B} className="limit" />
      <text x={sx(plan.allowedShortfallProbability) + 4} y={T + 11} className="tick">search limit {pct(plan.allowedShortfallProbability)}{plan.allowedShortfallProbability > plan.riskTolerance + 1e-9 ? ` (requested ${pct(plan.riskTolerance)})` : ''}</text>
      <path d={line} className="frontier" />
      {groupMarks(marks).map(g => (
        <g key={g.label} className={g.cls}>
          <circle cx={sx(Math.min(g.o.shortfallProbability, xMax))} cy={sy(g.o.expectedGrossInterest)} r={5} />
          <text x={sx(Math.min(g.o.shortfallProbability, xMax)) + 7} y={sy(g.o.expectedGrossInterest) - 6} className="mlabel">{g.label}</text>
        </g>
      ))}
      <text x={(L + W - R) / 2} y={H - 4} textAnchor="middle" className="axis-title">estimated chance of dipping below your buffer (simulation)</text>
    </svg>
  )
}

/**
 * Books one deposit or a whole recommended plan. The bank prices every leg, the customer gives one explicit consent,
 * and the bank books all legs in one transaction or none. If rates changed since the plan, the bank refuses and the
 * customer is asked to recompute instead of silently booking different terms.
 */
export function BookingDialog({ customerId, title, legs, buffer, planRateCardVersion, editable, products, onClose, onBooked, onStale }: {
  customerId: string; title: string; legs: BookingLeg[]; buffer: number; planRateCardVersion: number | null; editable: boolean
  /** When given (with editable), the customer picks the tenor too: opening an FD directly, without a plan. */
  products?: RateProduct[]
  onClose: () => void; onBooked: (msg: string) => void; onStale: () => void
}) {
  const [quote, setQuote] = useState<Quote | null>(null)
  const [ack, setAck] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<{ text: string; stale: boolean } | null>(null)
  const [amount, setAmount] = useState(legs[0]?.amount ?? 0)
  const [code, setCode] = useState(legs[0]?.productCode ?? '')
  const asked = editable ? [{ productCode: code, amount }] : legs

  const fail = (e: unknown) => {
    const err = e as ApiError
    setError({ text: err.message, stale: err.status === 409 && /rates/i.test(err.message) })
  }
  const getQuote = async () => {
    setBusy(true); setError(null); setAck(false)
    try { setQuote(await api.quote(customerId, asked, buffer, planRateCardVersion)) } catch (e) { fail(e) } finally { setBusy(false) }
  }
  const confirm = async () => {
    if (!quote) return
    setBusy(true); setError(null)
    try {
      const b = await api.confirm(customerId, quote.quoteId)
      onBooked(`Booked ${b.deposits.map(d => `${d.id} (${money(d.principal)} ${d.productCode}, matures ${date(d.maturityDate)})`).join(' + ')}. ` +
        `Debited ${money(b.totalDebited)} once; savings now ${money(b.balanceAfter)}.`)
    } catch (e) { fail(e) } finally { setBusy(false) }
  }
  const n = quote?.legs.length ?? asked.length
  // Portal: a transformed ancestor (panel fade-in) would otherwise trap position: fixed.
  return createPortal(
    <div className="backdrop" role="dialog" aria-modal="true" aria-labelledby="book-title">
      <div className="dialog">
        <h3 id="book-title">{title}</h3>
        <p className="muted">The planner only suggests. The bank prices {n > 1 ? `all ${n} deposits` : 'the deposit'}, and nothing moves until you confirm below.
          {n > 1 && ' All deposits are booked together in one step, or none are.'}</p>
        {editable && !quote && products && (
          <label className="field">Tenure and rate
            <select value={code} onChange={e => setCode(e.target.value)}>
              {products.map(p => <option key={p.code} value={p.code}>{p.name} · {p.tenorMonths} months · {pct(p.annualRate, 2)} p.a. ({money(p.minAmount)}–{money(p.maxAmount)})</option>)}
            </select>
          </label>
        )}
        {editable && !quote && (
          <label className="field">Amount (₹)
            <input type="number" min={0} step={1000} value={amount} onChange={e => setAmount(Number(e.target.value))} />
          </label>
        )}
        {!quote && !editable && (
          <ul className="flows">{legs.map(l => <li key={l.productCode}><span>{l.productCode}</span><span>{money(l.amount)}</span></li>)}</ul>
        )}
        {!quote && <div className="row"><button onClick={getQuote} disabled={busy || asked.some(l => l.amount <= 0)}>Get quote</button><button className="ghost" onClick={onClose}>Cancel</button></div>}
        {quote && (
          <>
            <table className="legs">
              <thead><tr><th>Deposit</th><th>Principal</th><th>Rate</th><th>Matures</th><th>Pays to savings</th></tr></thead>
              <tbody>{quote.legs.map(l => (
                <tr key={l.leg}><td>{l.productCode}</td><td>{money(l.amount)}</td><td>{pct(l.annualRate, 2)}</td><td>{date(l.maturityDate)}</td><td>{money(l.maturityAmount)}</td></tr>
              ))}</tbody>
            </table>
            <dl className="kv quote">
              <div><dt>Moved from savings now</dt><dd>{money(quote.totalAmount)}</dd></div>
              <div><dt>Total interest at maturity</dt><dd>{money(quote.totalInterest)}</dd></div>
              <div><dt>Savings balance after booking</dt><dd>{money(quote.balanceAfter)}</dd></div>
            </dl>
            {quote.warnings.map(w => <p key={w} className="warn-box">{w}</p>)}
            <p className="small-text">{quote.terms} If rates are republished before you confirm, this quote is withdrawn and you will need a new one.</p>
            <label className="check"><input type="checkbox" checked={ack} onChange={e => setAck(e.target.checked)} />
              I confirm moving {money(quote.totalAmount)} from savings into {quote.legs.length > 1 ? `these ${quote.legs.length} deposits, each` : 'this deposit,'} locked until the maturity date shown.</label>
            <div className="row"><button onClick={confirm} disabled={!ack || busy}>{quote.legs.length > 1 ? `Confirm all ${quote.legs.length} deposits` : 'Confirm booking'}</button><button className="ghost" onClick={onClose}>Cancel</button></div>
          </>
        )}
        {error && <div className="error">{error.text}{error.stale && <div className="row"><button onClick={onStale}>Recompute plan with current rates</button></div>}</div>}
      </div>
    </div>,
    document.body,
  )
}

const INSTRUCTION: Record<MaturityInstruction, string> = {
  payout: 'pay principal and interest to savings', 'renew-principal': 'renew the principal and pay the interest to savings', 'renew-all': 'renew principal and interest',
}

export function Account({ c, onChanged }: { c: CustomerDetail; onChanged: (msg: string) => void }) {
  const [open, setOpen] = useState(false)
  const [breaking, setBreaking] = useState<string | null>(null)
  const [range, setRange] = useState<{ from: string; to: string } | null>(null)
  const [products, setProducts] = useState<RateProduct[] | null>(null)
  const openFd = async () => { try { setProducts((await api.offers()).products) } catch (e) { onChanged((e as Error).message) } }
  const status = (d: CustomerDetail['deposits'][number]) =>
    d.status === 'Active' ? 'Active' : d.status === 'Closed' ? `Closed early ${date(d.paidOutOn)}` : `Paid ${date(d.paidOutOn)}`
  return (
    <section className="panel">
      <h2>{c.name}</h2>
      <p className="muted">{c.profile} · customer ID <code>{c.id}</code>{c.historyDays > 0 && <> · {c.historyDays} days of history · typical monthly outflow {money(c.monthlyOutflow)}</>}</p>
      <div className="balance"><span>Savings balance</span><strong>{money(c.balance)}</strong></div>
      <p className="muted small-text">Savings interest {pct(c.savingsRate, 2)} p.a., accrued daily on the closing balance and credited monthly.
        Accrued this month, not yet credited: <strong>{money(c.interestAccruedThisPeriod)}</strong>.</p>
      <CashForm customerId={c.id} onDone={onChanged} />
      <h4>Fixed deposits</h4>
      <div className="row"><button className="ghost small" onClick={openFd} disabled={c.balance <= 0}>Open a fixed deposit…</button></div>
      {c.deposits.length === 0 ? <p className="muted">None yet.</p> : (
        <div className="table-scroll"><table className="legs">
          <thead><tr><th>Deposit</th><th>Principal</th><th>Rate</th><th>Matures</th><th>Status</th></tr></thead>
          <tbody>{c.deposits.map(d => (
            <tr key={d.id}><td>{d.id}<br /><span className="muted">{d.productCode}</span></td><td>{money(d.principal)}<br /><span className="muted">→ {money(d.paidAmount ?? d.maturityAmount)}</span>{d.tdsDeducted > 0 && <><br /><span className="muted">TDS {money(d.tdsDeducted)}</span></>}</td><td>{pct(d.annualRate, 2)}<br /><span className="muted">card v{d.rateCardVersion}</span></td><td>{date(d.maturityDate)}
                {d.status === 'Active'
                  ? <><br /><select className="mini" aria-label={`At maturity of ${d.id}`} value={d.maturityInstruction}
                      onChange={e => api.setInstruction(c.id, d.id, e.target.value as MaturityInstruction).then(
                        x => onChanged(`At maturity, ${x.id} will ${INSTRUCTION[x.maturityInstruction]}.`), err => onChanged((err as Error).message))}>
                      <option value="payout">Pay out</option><option value="renew-principal">Renew principal</option><option value="renew-all">Renew all</option>
                    </select></>
                  : d.renewedTo && <><br /><span className="muted">renewed as {d.renewedTo}</span></>}
                {d.renewedFrom && <><br /><span className="muted">renewal of {d.renewedFrom}</span></>}</td>
              <td><span className={`pill ${d.status === 'Active' ? 'pill-on' : 'pill-done'}`}>{status(d)}</span>
                {d.status === 'Active' && d.maturityDate > c.clock && <><br /><button className="link" onClick={() => setBreaking(d.id)}>Withdraw early…</button></>}</td></tr>
          ))}</tbody>
        </table></div>
      )}
      <div className="row">
        <button className="link" onClick={() => setOpen(!open)}>{open ? 'Hide' : 'Show'} recent transactions</button>
        <a className="link" href={api.statementCsvUrl(c.id)} download>Statement, last 90 days (CSV)</a>
        <button className="link" onClick={() => setRange(range ? null : { from: c.clock.slice(0, 8) + '01', to: c.clock })}>Other dates…</button>
      </div>
      {range && <div className="row">
        <label className="field">From<input type="date" value={range.from} max={range.to} onChange={e => setRange({ ...range, from: e.target.value })} /></label>
        <label className="field">To<input type="date" value={range.to} max={c.clock} onChange={e => setRange({ ...range, to: e.target.value })} /></label>
        <a className="link" href={api.statementCsvUrl(c.id, range.from, range.to)} download>Download CSV</a>
      </div>}
      {open && (
        <table className="txns"><tbody>{c.recent.map((t, i) => (
          <tr key={i}><td>{date(t.date)}</td><td>{t.description}</td><td className={t.amount < 0 ? 'neg' : 'pos'}>{money(t.amount)}</td></tr>
        ))}</tbody></table>
      )}
      {products && products.length > 0 && <BookingDialog customerId={c.id} title="Open a fixed deposit" editable products={products}
        legs={[{ productCode: products[Math.min(2, products.length - 1)].code, amount: Math.min(100000, Math.floor(c.balance / 1000) * 1000) }]}
        buffer={c.suggestedBuffer} planRateCardVersion={null} onClose={() => setProducts(null)} onStale={() => setProducts(null)}
        onBooked={msg => { setProducts(null); onChanged(msg) }} />}
      {breaking && <BreakDialog customerId={c.id} depositId={breaking} onClose={() => setBreaking(null)}
        onDone={msg => { setBreaking(null); onChanged(msg) }} />}
    </section>
  )
}

/** Savings cash deposit / withdrawal. The server checks the balance and logs one ledger entry per movement. */
function CashForm({ customerId, onDone }: { customerId: string; onDone: (msg: string) => void }) {
  const [amount, setAmount] = useState(10000)
  const [note, setNote] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  // One id per intended movement: kept when the same request is retried after a failure, replaced after success or a change.
  const pending = useRef<{ sig: string; id: string } | null>(null)
  const go = async (kind: 'deposit' | 'withdraw') => {
    setBusy(true); setError(null)
    const sig = `${kind}|${amount}|${note}`
    if (pending.current?.sig !== sig) pending.current = { sig, id: crypto.randomUUID() }
    try {
      const r = await api.cash(customerId, kind, amount, note, pending.current.id)
      pending.current = null
      setNote('')
      onDone(`${kind === 'deposit' ? 'Deposited' : 'Withdrew'} ${money(Math.abs(r.amount))}. Savings balance now ${money(r.balanceAfter)}.`)
    } catch (e) { setError((e as Error).message) } finally { setBusy(false) }
  }
  return (
    <div className="cash">
      <h4>Deposit or withdraw cash</h4>
      <div className="fields">
        <label className="field">Amount (₹)<input type="number" min={1} step={1000} value={amount} onChange={e => setAmount(Number(e.target.value))} /></label>
        <label className="field">Note (optional)<input maxLength={80} value={note} onChange={e => setNote(e.target.value)} /></label>
      </div>
      <div className="row">
        <button className="ghost" disabled={busy || !(amount > 0)} onClick={() => go('deposit')}>Deposit</button>
        <button className="ghost" disabled={busy || !(amount > 0)} onClick={() => go('withdraw')}>Withdraw</button>
      </div>
      {error && <p className="error">{error}</p>}
    </div>
  )
}

/** Premature withdrawal: server-priced preview, explicit acknowledgement, then confirm with the previewed payout. */
function BreakDialog({ customerId, depositId, onClose, onDone }: { customerId: string; depositId: string; onClose: () => void; onDone: (msg: string) => void }) {
  const [p, setP] = useState<BreakPreview | null>(null)
  const [ack, setAck] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  useEffect(() => {
    let live = true
    api.breakPreview(customerId, depositId).then(x => { if (live) setP(x) }, e => { if (live) setError((e as Error).message) })
    return () => { live = false }
  }, [customerId, depositId])
  const confirm = async () => {
    if (!p) return
    setBusy(true); setError(null)
    try {
      const r = await api.breakDeposit(customerId, depositId, p.payout)
      onDone(`${depositId} closed early. ${money(r.payout - r.tds)} credited${r.tds > 0 ? ` after ${money(r.tds)} TDS` : ''}; savings balance now ${money(r.balanceAfter)}.`)
    } catch (e) { setError((e as Error).message); setP(await api.breakPreview(customerId, depositId).catch(() => null)); setAck(false) }
    finally { setBusy(false) }
  }
  // Portal: a transformed ancestor (panel fade-in) would otherwise trap position: fixed.
  return createPortal(
    <div className="backdrop" role="dialog" aria-modal="true" aria-labelledby="break-title">
      <div className="dialog">
        <h3 id="break-title">Withdraw {depositId} early</h3>
        {!p && !error && <p className="muted">Pricing…</p>}
        {p && (
          <>
            <table className="legs"><tbody>
              <tr><td>Principal</td><td>{money(p.principal)}</td></tr>
              <tr><td>Days held (to {date(p.asOf)})</td><td>{p.daysHeld}</td></tr>
              <tr><td>Interest rate paid</td><td>{pct(p.effectiveRate, 2)} <span className="muted">({pct(p.contractRate, 2)} − {pct(p.penaltyRate, 1)} penalty)</span></td></tr>
              <tr><td>Interest</td><td>{money(p.interest)}</td></tr>
              {p.tds > 0 && <tr><td>Payout before tax</td><td>{money(p.payout)}</td></tr>}
              {p.tds > 0 && <tr><td>TDS on interest <span className="muted small-text">({p.tdsBasis})</span></td><td className="neg">−{money(p.tds)}</td></tr>}
              <tr><td><strong>Credited to savings</strong></td><td><strong>{money(p.netCredit)}</strong></td></tr>
              <tr><td>Interest given up vs. maturity</td><td className="neg">{money(p.interestForgone)}</td></tr>
            </tbody></table>
            <p className="small-text">{p.terms}</p>
            <label className="check"><input type="checkbox" checked={ack} onChange={e => setAck(e.target.checked)} /> I understand I give up {money(p.interestForgone)} of interest.</label>
          </>
        )}
        {error && <p className="error">{error}</p>}
        <div className="row">
          <button disabled={!p || !ack || busy} onClick={confirm}>{busy ? 'Processing…' : `Confirm early withdrawal`}</button>
          <button className="ghost" onClick={onClose}>Cancel</button>
        </div>
      </div>
    </div>,
    document.body,
  )
}

export function Forecast({ plan }: { plan: PlanResult }) {
  return (
    <div className="forecast">
      <table className="compare">
        <thead><tr><th>Net cash flow over</th><th>Pessimistic (5%)</th><th>Median</th><th>Optimistic (95%)</th><th>Known flows only</th></tr></thead>
        <tbody>{plan.forecasts.map(f => (
          <tr key={f.horizonDays}><td>{f.horizonDays} days</td><td className={f.p05 < 0 ? 'neg' : ''}>{money(f.p05)}</td><td>{money(f.p50)}</td><td>{money(f.p95)}</td><td>{money(f.knownNet)}</td></tr>
        ))}</tbody>
      </table>
      <div className="two">
        <div>
          <h4>Known obligations</h4>
          {plan.knownObligations.length === 0 && plan.declaredExpenses.length === 0 ? <p className="muted">None detected.</p> :
            <ul className="flows">
              {plan.knownObligations.map(k => <li key={k.description}><span>{k.description}</span><span>{money(k.amount)} / {k.periodDays === 30 ? 'month' : `${k.periodDays} days`}</span></li>)}
              {plan.declaredExpenses.map(e => <li key={e.label + e.date} className="declared"><span>{e.label} · {date(e.date)} (you added)</span><span>{money(-e.amount)}</span></li>)}
            </ul>}
        </div>
        <div>
          <h4>Known income</h4>
          {plan.knownIncome.length === 0 ? <p className="muted">No regular income detected, so income comes from the uncertain part.</p> :
            <ul className="flows">{plan.knownIncome.map(k => <li key={k.description}><span>{k.description}</span><span>{money(k.amount)} / month</span></li>)}</ul>}
        </div>
      </div>
    </div>
  )
}
