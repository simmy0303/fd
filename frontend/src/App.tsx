import { useCallback, useEffect, useState } from 'react'
import type { BookingLeg, CustomerDetail, DepositLeg, Me, Mode, PlanInputs, PlanOption, PlanResult, RateCard } from './api'
import { api, setUnauthorizedHandler } from './api'
import { Account, BookingDialog, CompareTable, Forecast, PlanCard, TradeoffChart } from './components'
import { AdminReports } from './admin'
import { BRAND, ConfirmEmail, IdleGuard, ProfilePanel, ResetPassword, SecurityPanel, SignIn } from './account'
import { EvaluationView } from './eval'
import { explainChange } from './explain'
import { addDays, date, money, pct } from './format'

interface Snapshot { inputs: PlanInputs; plan: PlanResult; rateCardVersion: number }
interface BookingRequest { title: string; legs: BookingLeg[]; editable: boolean }

export default function App() {
  const [me, setMe] = useState<Me | null | undefined>(undefined)
  const [tab, setTab] = useState<'main' | 'eval' | 'security'>('main')
  const [clock, setClock] = useState<string | null>(null)
  const [mode, setMode] = useState<Mode | null>(null)
  const [notice, setNotice] = useState<string | null>(null)

  useEffect(() => {
    setUnauthorizedHandler(() => { setMe(null); setNotice('Your session ended. Sign in again to continue.') })
    api.me().then(setMe, () => setMe(null))
    api.mode().then(setMode, () => {})
  }, [])
  useEffect(() => {
    if (!me) return
    // The business date is moved by an admin elsewhere: re-read it on load, when the tab regains focus, and every minute.
    const load = () => { api.clock().then(c => setClock(c.date), () => {}) }
    load()
    const id = window.setInterval(load, 60_000)
    window.addEventListener('focus', load)
    return () => { window.clearInterval(id); window.removeEventListener('focus', load) }
  }, [me])

  const signOut = async () => { await api.logout().catch(() => {}); setMe(null); setTab('main'); setNotice(null) }
  const idleOut = useCallback(async () => {
    await api.logout().catch(() => {}); setMe(null); setTab('main')
    setNotice(`You were signed out after ${mode?.sessionIdleMinutes ?? 15} minutes without activity.`)
  }, [mode?.sessionIdleMinutes])

  if (window.location.pathname === '/reset-password') return <ResetPassword />
  if (window.location.pathname === '/confirm-email') return <ConfirmEmail />
  if (me === undefined) return <p className="muted pad">Loading…</p>
  if (me === null) return <SignIn mode={mode} notice={notice} onSignedIn={m => { setMe(m); setTab('main'); setNotice(null) }} />

  return (
    <div className="app">
      {mode && <IdleGuard minutes={mode.sessionIdleMinutes} onTimeout={idleOut} />}
      <header className="top">
        <div className="brand"><span className="seal" aria-hidden="true">FD</span><div><strong>{BRAND}</strong><br /><span className="muted">Savings &amp; fixed deposits{mode?.mode === 'demo' ? ' · demo data' : ''}</span></div></div>
        <nav>
          <button className={tab === 'main' ? 'tab on' : 'tab'} onClick={() => setTab('main')}>{me.role === 'admin' ? 'Bank admin' : 'My accounts'}</button>
          <button className={tab === 'eval' ? 'tab on' : 'tab'} onClick={() => setTab('eval')}>Evaluation</button>
          <button className={tab === 'security' ? 'tab on' : 'tab'} onClick={() => setTab('security')}>Security{me.emailConfirmed === false ? ' •' : ''}</button>
        </nav>
        <div className="clock">
          <span>Business date <strong>{clock ? date(clock) : '…'}</strong></span>
          <span className="muted">· {me.displayName}</span>
          <button className="small ghost" onClick={signOut}>Sign out</button>
        </div>
      </header>
      {tab === 'security' ? <main className="narrow"><SecurityPanel me={me} onMe={setMe} /></main> : tab === 'eval' ? <EvaluationView /> : me.role === 'admin'
        ? <AdminHome live={mode?.mode !== 'demo'} onClock={setClock} />
        : <CustomerHome customerId={me.customerId!} clock={clock} />}
    </div>
  )
}

// ---------------------------------------------------------------------------------------------- customer
function CustomerHome({ customerId, clock }: { customerId: string; clock: string | null }) {
  const [detail, setDetail] = useState<CustomerDetail | null>(null)
  const [inputs, setInputs] = useState<PlanInputs | null>(null)
  const [current, setCurrent] = useState<Snapshot | null>(null)
  const [previous, setPrevious] = useState<Snapshot | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [toast, setToast] = useState<string | null>(null)
  const [booking, setBooking] = useState<BookingRequest | null>(null)

  const runPlan = useCallback(async (inp: PlanInputs, prev: Snapshot | null) => {
    setBusy(true); setError(null)
    try { const r = await api.plan(customerId, inp); setPrevious(prev); setCurrent({ inputs: inp, plan: r.plan, rateCardVersion: r.rateCardVersion }) }
    catch (e) { setError((e as Error).message) } finally { setBusy(false) }
  }, [customerId])

  /** Shows the account and plans with either the kept inputs or fresh defaults. */
  const start = useCallback((d: CustomerDetail, keep: PlanInputs | null) => {
    const inp: PlanInputs = keep ?? { maxLockMonths: 12, minBuffer: d.suggestedBuffer, riskTolerance: 0.05, extraExpenses: [] }
    setDetail(d); setInputs(inp)
    return runPlan(inp, null)
  }, [runPlan])
  const reload = async (keep: PlanInputs | null) => {
    try { await start(await api.customer(customerId), keep) } catch (e) { setError((e as Error).message) }
  }

  useEffect(() => {
    let live = true
    api.customer(customerId).then(d => { if (live) start(d, null) }, e => { if (live) setError((e as Error).message) })
    return () => { live = false }
  }, [customerId, start])
  // The business date moved (new calendar day, or an admin in demo mode): refresh balances and the plan.
  const stale = !!(clock && detail && clock !== detail.clock)
  const keep = current?.inputs ?? null
  useEffect(() => {
    if (!stale) return
    let live = true
    api.customer(customerId).then(d => { if (live) start(d, keep) }, e => { if (live) setError((e as Error).message) })
    return () => { live = false }
  }, [stale, customerId, start, keep])

  const dirty = !!(inputs && current && JSON.stringify(inputs) !== JSON.stringify(current.inputs))

  return (
    <>
      {toast && <div className="toast" onClick={() => setToast(null)}>{toast} <span className="muted">(dismiss)</span></div>}
      <main className="grid">
        <aside>
          {detail && <Account c={detail} onChanged={async msg => { setToast(msg); await reload(current?.inputs ?? null) }} />}
          {detail && <ProfilePanel customerId={customerId} refreshKey={`${detail.clock}|${detail.balance}|${detail.deposits.length}`} />}
        </aside>
        <div className="main">
          {inputs && detail && (
            <section className="panel inputs">
              <h4>Your constraints</h4>
              <div className="fields">
                <label className="field">Maximum lock-up
                  <select value={inputs.maxLockMonths} onChange={e => setInputs({ ...inputs, maxLockMonths: Number(e.target.value) })}>
                    {[3, 6, 12, 24].map(m => <option key={m} value={m}>{m} months</option>)}
                  </select>
                </label>
                <label className="field">Minimum cash buffer (₹)
                  <input type="number" step={5000} min={0} value={inputs.minBuffer} onChange={e => setInputs({ ...inputs, minBuffer: Number(e.target.value) })} />
                </label>
                <label className="field">Requested risk tolerance
                  <select value={inputs.riskTolerance} onChange={e => setInputs({ ...inputs, riskTolerance: Number(e.target.value) })}>
                    <option value={0.01}>1%</option>
                    <option value={0.02}>2% (lower risk, a little less interest)</option>
                    <option value={0.05}>5% (default)</option>
                    <option value={0.1}>10%</option>
                  </select>
                </label>
              </div>
              <p className="muted small-text">The tolerance caps the <em>simulated</em> chance of dipping below your buffer. It is a modelling target, not a guarantee.
                The Evaluation tab shows what actually happened at 2% and 5% in held-out tests.</p>
              <ExpenseEditor key={detail.clock} clock={detail.clock} inputs={inputs} setInputs={setInputs} />
              <div className="row">
                <button onClick={() => runPlan(inputs, current)} disabled={busy}>{busy ? 'Computing…' : dirty ? 'Recompute plan' : 'Recompute'}</button>
                {dirty && <span className="muted small-text">Inputs changed since the plan below.</span>}
              </div>
            </section>
          )}
          {error && <p className="error">{error}</p>}
          {current && <PlanView snap={current} prev={previous}
            onBook={(l: DepositLeg) => setBooking({ title: `Book ${l.productCode} only`, legs: [{ productCode: l.productCode, amount: l.amount }], editable: true })}
            onBookPlan={(o: PlanOption) => setBooking({ title: o.deposits.length > 1 ? `Book this ${o.deposits.length}-deposit plan` : 'Book this plan',
              legs: o.deposits.map(d => ({ productCode: d.productCode, amount: d.amount })), editable: false })} />}
        </div>
      </main>
      {booking && current && (
        <BookingDialog customerId={customerId} title={booking.title} legs={booking.legs} editable={booking.editable}
          buffer={current.plan.minBuffer} planRateCardVersion={current.rateCardVersion} onClose={() => setBooking(null)}
          onStale={() => { setBooking(null); runPlan(current.inputs, current) }}
          onBooked={async msg => { setBooking(null); setToast(msg); setPrevious(null); await reload(current.inputs) }} />
      )}
    </>
  )
}

function ExpenseEditor({ clock, inputs, setInputs }: { clock: string; inputs: PlanInputs; setInputs: (i: PlanInputs) => void }) {
  const [d, setD] = useState(() => addDays(clock, 150))
  const [amt, setAmt] = useState(200000)
  const [label, setLabel] = useState('Home renovation')
  return (
    <div className="expenses">
      <h4>Planned expenses</h4>
      {inputs.extraExpenses.length === 0 && <p className="muted small-text">Add a known future bill (fees, a purchase) so the plan keeps that money reachable.</p>}
      <ul className="flows">
        {inputs.extraExpenses.map((e, i) => (
          <li key={i}><span>{e.label} · {date(e.date)}</span><span>{money(e.amount)} <button className="link" onClick={() => setInputs({ ...inputs, extraExpenses: inputs.extraExpenses.filter((_, j) => j !== i) })}>remove</button></span></li>
        ))}
      </ul>
      <div className="fields">
        <label className="field">Label<input value={label} onChange={e => setLabel(e.target.value)} /></label>
        <label className="field">Date<input type="date" min={clock} value={d} onChange={e => setD(e.target.value)} /></label>
        <label className="field">Amount (₹)<input type="number" min={1} step={5000} value={amt} onChange={e => setAmt(Number(e.target.value))} /></label>
        <button className="ghost" onClick={() => setInputs({ ...inputs, extraExpenses: [...inputs.extraExpenses, { date: d, amount: amt, label: label || 'Planned expense' }] })} disabled={amt <= 0 || d < clock}>Add expense</button>
      </div>
    </div>
  )
}

/** Keeps requested tolerance, effective search limit, plan risk and all-liquid risk visibly separate. */
function RiskStrip({ p }: { p: PlanResult }) {
  const fb = p.method === 'fallback-rule'
  const raised = !fb && p.allowedShortfallProbability > p.riskTolerance + 1e-9
  return (
    <section className={`panel risk ${fb ? 'fallback' : ''}`}>
      <h4>Risk, as estimated by the simulation</h4>
      <div className="risk-grid">
        <div><span>You requested</span><strong>{pct(p.riskTolerance)}</strong><em>max simulated chance of dipping below {money(p.minBuffer)}</em></div>
        <div><span>Recommended plan</span><strong>{fb ? 'not estimated' : pct(p.preferred.shortfallProbability)}</strong><em>{fb ? 'separate rule, see below' : `estimate from ${p.scenarioCount} simulated paths`}</em></div>
        <div><span>Keep everything liquid</span><strong>{fb ? 'not estimated' : pct(p.allLiquid.shortfallProbability)}</strong><em>{fb ? '' : 'same simulated paths, no deposits'}</em></div>
        {raised && <div className="raised"><span>Effective search limit</span><strong>{pct(p.allowedShortfallProbability)}</strong><em>differs from your request</em></div>}
      </div>
      {raised && <p className="small-text"><strong>Why the limit differs:</strong> staying fully liquid already has an estimated {pct(p.allLiquid.shortfallProbability)} chance
        of dipping below your buffer, which is above the {pct(p.riskTolerance)} you asked for. No plan can get under that. The planner therefore searched up to {pct(p.allowedShortfallProbability)} and
        only accepts deposits that add no estimated risk beyond staying liquid.</p>}
      {fb && <p className="small-text"><strong>Sparse-history fallback, a separate rule:</strong> with only {p.historyDays} days of history the scenario model isn't used, and your requested tolerance is
        not applied. The rule keeps buffer + planned expenses + 6 × observed monthly outflow × 1.25 liquid and allows one deposit of at most 6 months.</p>}
      <p className="muted small-text">All percentages here are simulation estimates, not guarantees. In held-out synthetic tests, realised shortfall rates differed from the estimates (Evaluation tab).</p>
    </section>
  )
}

function PlanView({ snap, prev, onBook, onBookPlan }: { snap: Snapshot; prev: Snapshot | null; onBook: (l: DepositLeg) => void; onBookPlan: (o: PlanOption) => void }) {
  const p = snap.plan
  const fb = p.method === 'fallback-rule'
  const change = prev ? explainChange(prev.inputs, prev.plan, snap.inputs, p) : null
  return (
    <>
      <section className={`panel verdict ${fb ? 'fallback' : ''}`}>
        <span className="eyebrow">{fb ? 'Sparse-history fallback rule (not the scenario planner)' : `Scenario planner · ${p.scenarioCount} simulated paths over ${p.horizonDays} days`}</span>
        <h2>{p.preferred.deposits.length === 0 ? 'Keep everything liquid for now' : p.preferred.summary.split('.')[0] + '.'}</h2>
        <p><strong>{p.binding.title}.</strong> {p.binding.detail}</p>
      </section>

      <RiskStrip p={p} />

      {change && (
        <section className="panel change">
          <h4>What changed and why</h4>
          {change.inputs.length > 0 && <ul>{change.inputs.map(s => <li key={s}>{s}</li>)}</ul>}
          <p>{change.outcome}</p>
          <ul className="muted">{change.detail.map(s => <li key={s}>{s}</li>)}</ul>
        </section>
      )}

      <div className="side-by-side">
        <PlanCard option={p.preferred} tone="primary" fallback={fb} onBook={onBook} onBookPlan={onBookPlan} />
        {p.alternative && <PlanCard option={p.alternative} tone="alt" fallback={fb} onBook={onBook} onBookPlan={onBookPlan} />}
      </div>

      <section className="panel">
        <h4>Compared with simple choices, including keeping everything liquid</h4>
        <CompareTable plan={p} />
        {!fb && <p className="muted small-text">Same {p.scenarioCount} simulated paths for every option; risk columns are simulation estimates. “Rule of thumb” keeps buffer + 3 × average monthly outflow + planned expenses liquid and puts the rest in one deposit at the longest tenor you allow.</p>}
      </section>

      {!fb && (
        <section className="panel">
          <h4>Interest vs. estimated liquidity risk</h4>
          <TradeoffChart plan={p} />
          <p className="muted small-text">The line shows the best expected interest the planner found at each level of simulated risk. The shaded area is the search limit. Moving right earns more but makes it likelier you'll dip below {money(p.minBuffer)}.</p>
        </section>
      )}

      <section className="panel">
        <h4>Cash-flow forecast</h4>
        <Forecast plan={p} />
      </section>

      <section className="panel">
        <h4>Why this plan</h4>
        <ul className="drivers">{p.drivers.map(d => <li key={d.code + d.title}><strong>{d.title}.</strong> {d.detail}</li>)}</ul>
        <details><summary>Assumptions</summary><ul className="small-text">{p.assumptions.map(a => <li key={a}>{a}</li>)}</ul></details>
      </section>
    </>
  )
}

// ---------------------------------------------------------------------------------------------- admin
function AdminHome({ live, onClock }: { live: boolean; onClock: (d: string) => void }) {
  const [card, setCard] = useState<RateCard | null>(null)
  const [history, setHistory] = useState<RateCard[]>([])
  const [draft, setDraft] = useState<Record<string, string>>({})
  const [savings, setSavings] = useState('')
  const [msg, setMsg] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [reportKey, setReportKey] = useState(0)

  const apply = useCallback((r: { current: RateCard; history: RateCard[] }) => {
    setCard(r.current); setHistory(r.history)
    setDraft(Object.fromEntries(r.current.products.map(p => [p.code, (p.annualRate * 100).toFixed(2)])))
    setSavings((r.current.savingsRate * 100).toFixed(2))
  }, [])
  const refresh = async () => apply(await api.rates())
  useEffect(() => {
    let live = true
    api.rates().then(r => { if (live) apply(r) }, e => { if (live) setError((e as Error).message) })
    return () => { live = false }
  }, [apply])

  const act = async (f: () => Promise<string>) => {
    setBusy(true); setError(null); setMsg(null)
    try { setMsg(await f()); await refresh(); onClock((await api.clock()).date); setReportKey(k => k + 1) } catch (e) { setError((e as Error).message) } finally { setBusy(false) }
  }
  const publish = () => act(async () => {
    if (!card) return ''
    const changes = card.products.map(p => ({ productCode: p.code, annualRate: Number(draft[p.code]) / 100 }))
      .filter(c => Math.abs(c.annualRate - card.products.find(p => p.code === c.productCode)!.annualRate) > 1e-9)
    const s = Number(savings) / 100
    const r = await api.publishRates(changes, Math.abs(s - card.savingsRate) > 1e-9 ? s : null)
    return `Published rate card v${r.card.version}. Changed: ${r.changedProducts.join(', ') || 'savings rate only'}. Invalidated ${r.invalidatedQuotes} open quote(s). Booked deposits keep their original terms.`
  })
  const payouts = (r: { date: string; payouts: { customerId: string; deposit: { id: string; maturityAmount: number } }[]; run: { interestCredits: number; interestCredited: number } }) =>
    `Business date ${date(r.date)}. ` + (r.payouts.length ? `Paid: ${r.payouts.map(p => `${p.deposit.id} ${money(p.deposit.maturityAmount)} → ${p.customerId}`).join('; ')}.` : 'No deposits matured.')
    + (r.run.interestCredits ? ` Credited savings interest ${money(r.run.interestCredited)} (${r.run.interestCredits} credit(s)).` : '')

  if (!card) return <main className="single">{error ? <p className="error">{error}</p> : <p className="muted">Loading…</p>}</main>
  const changed = card.products.some(p => Math.abs(Number(draft[p.code]) / 100 - p.annualRate) > 1e-9) || Math.abs(Number(savings) / 100 - card.savingsRate) > 1e-9
  return (
    <main className="single">
      {msg && <div className="toast" onClick={() => setMsg(null)}>{msg}</div>}
      {error && <p className="error">{error}</p>}
      <AdminReports key={reportKey} />
      <section className="panel">
        <h2>Rate card v{card.version}</h2>
        <p className="muted">Effective from {date(card.effectiveFrom)} · published by {card.publishedBy}. Publishing a change applies to new quotes and new plans,
          invalidates unconfirmed quotes for the changed products, and leaves booked deposits on the terms they were booked at.</p>
        <table className="compare">
          <thead><tr><th>Product</th><th>Tenor</th><th>Min–max per deposit</th><th>Current rate</th><th>New rate (% p.a.)</th></tr></thead>
          <tbody>
            {card.products.map(p => (
              <tr key={p.code}><td>{p.code}</td><td>{p.tenorMonths} months</td><td>{money(p.minAmount)}–{money(p.maxAmount)}</td><td>{pct(p.annualRate, 2)}</td>
                <td><input className="rate" type="number" step="0.05" min="0.05" max="19.95" value={draft[p.code] ?? ''} onChange={e => setDraft({ ...draft, [p.code]: e.target.value })} /></td></tr>
            ))}
            <tr><td>Savings</td><td>—</td><td>—</td><td>{pct(card.savingsRate, 2)}</td>
              <td><input className="rate" type="number" step="0.05" min="0.05" max="19.95" value={savings} onChange={e => setSavings(e.target.value)} /></td></tr>
          </tbody>
        </table>
        <div className="row"><button onClick={publish} disabled={busy || !changed}>Publish new rate card</button>{!changed && <span className="muted small-text">Edit a rate to publish.</span>}</div>
      </section>
      <section className="panel">
        <h4>Business date and end-of-day processing</h4>
        <div className="row">
          {!live && <button className="ghost" disabled={busy} onClick={() => act(async () => payouts(await api.advance(31)))}>Advance 1 month</button>}
          {!live && <button className="ghost" disabled={busy} onClick={() => act(async () => payouts(await api.advance(183)))}>Advance 6 months</button>}
          <button className="ghost" disabled={busy} onClick={() => act(async () => payouts(await api.settle()))}>Run end-of-day now</button>
          {!live && <button className="ghost" disabled={busy} onClick={() => act(async () => { await api.reset(); return 'Demo data reset to 5 Jan 2026 and rate card v1.' })}>Reset demo</button>}
        </div>
        {live && <p className="muted small-text">Live mode: the business date is today's date in India and moves forward by itself.</p>}
        <p className="muted small-text">End-of-day processing pays matured deposits and accrues savings interest daily (credited on the 1st of each month). It runs on a schedule,
          after every date change, and on demand, always as one idempotent database transaction: a deposit or a month of interest is never credited twice.</p>
      </section>
      {history.length > 0 && (
        <section className="panel">
          <h4>Earlier rate cards</h4>
          <table className="compare"><thead><tr><th>Version</th><th>Effective from</th><th>By</th>{card.products.map(p => <th key={p.code}>{p.code}</th>)}<th>Savings</th></tr></thead>
            <tbody>{history.map(h => (
              <tr key={h.version}><td>v{h.version}</td><td>{date(h.effectiveFrom)}</td><td>{h.publishedBy}</td>
                {card.products.map(p => <td key={p.code}>{pct(h.products.find(x => x.code === p.code)?.annualRate ?? 0, 2)}</td>)}<td>{pct(h.savingsRate, 2)}</td></tr>
            ))}</tbody></table>
        </section>
      )}
    </main>
  )
}
