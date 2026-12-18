import { useEffect, useState } from 'react'
import type { DecisionRow, EvalResults } from './api'
import { api } from './api'
import { money, pct } from './format'

const MAIN = ['all liquid', 'baseline: 3-month reserve + 1 FD', 'baseline: 6-month reserve + 1 FD', 'planner (α=1%)', 'planner (α=2%)', 'planner (α=5%)', 'planner (α=10%)']

export function EvaluationView() {
  const [r, setR] = useState<EvalResults | null>(null)
  const [err, setErr] = useState<string | null>(null)
  useEffect(() => { api.evaluation().then(setR).catch(e => setErr((e as Error).message)) }, [])
  if (err) return <main className="single"><p className="error">{err}</p></main>
  if (!r) return <main className="single"><p className="muted">Loading evaluation…</p></main>

  const fc = (set: string) => r.forecast.filter(f => f.set === set && f.subset === 'all')
  const dec = (set: string, subset: string, methods?: string[]) =>
    r.decisions.filter(d => d.set === set && d.subset === subset && (!methods || methods.includes(d.method)))
      .sort((a, b) => order(a.method) - order(b.method))
  return (
    <main className="single">
      <section className="panel">
        <h2>Evaluation (synthetic data){r.quick ? ' · quick mode' : ''}</h2>
        <p className="muted">Held-out test period from 2024; priors fitted on data before 2023; dispersion calibrated on Jan–Sep 2023; Oct–Dec 2023 embargoed.
          {` ${r.data.baseCustomers} base and ${r.data.shiftedCustomers} shifted-regime customers (more shocks, more volatility, 25% spending step-up). `}
          Results describe this simulation only. See README for the generator and reproduction commands.</p>
      </section>
      <RiskSettingTable r={r} />
      {['base', 'shifted'].map(set => (
        <section className="panel" key={set}>
          <h4>Forecast quality: {set} customers</h4>
          <table className="compare"><thead><tr><th>Horizon</th><th>Method</th><th>n</th><th>MAE</th><th>Rel. MAE</th><th>80% cov.</th><th>90% cov.</th><th>Pinball</th></tr></thead>
            <tbody>{fc(set).map(f => (
              <tr key={f.method + f.horizon} className={f.method === 'scenario (calibrated)' ? 'hl' : ''}><td>{f.horizon}d</td><td>{f.method}</td><td>{f.n}</td><td>{money(f.mae)}</td><td>{pct(f.relMae)}</td><td>{pct(f.coverage80)}</td><td>{pct(f.coverage90)}</td><td>{money(f.pinball)}</td></tr>
            ))}</tbody></table>
        </section>
      ))}
      {['base', 'shifted'].map(set => (
        <section className="panel" key={'d' + set}>
          <h4>Decision quality on realised futures: {set}</h4>
          <DecisionTable rows={dec(set, 'all', MAIN)} />
        </section>
      ))}
      <section className="panel">
        <h4>Paired: planner (α=5%) minus 3-month-reserve baseline</h4>
        <p className="muted small-text">The interval covers only this comparison (5% setting vs the 3-month rule). It comes from a bootstrap over decisions, and each customer contributes up to four decisions,
          so decisions are not independent and the interval is likely too narrow. The extra interest comes with more shortfalls (see the first table).</p>
        <table className="compare"><thead><tr><th>Set</th><th>n</th><th>Mean interest diff (95% CI)</th><th>Planner earns more</th><th>Shortfall: only planner / only baseline / both</th></tr></thead>
          <tbody>{r.pairedVsBaseline.map(p => (
            <tr key={p.set}><td>{p.set}</td><td>{p.n}</td><td>{money(p.meanGrossDiff)} ({money(p.meanGrossDiffCi95[0])} to {money(p.meanGrossDiffCi95[1])})</td><td>{pct(p.aEarnsMoreShare)}</td><td>{p.onlyAShortfall} / {p.onlyBShortfall} / {p.bothShortfall}</td></tr>
          ))}</tbody></table>
      </section>
      {r.riskCalibration && (
        <section className="panel">
          <h4>Is the planner's own risk estimate honest? (α=5%)</h4>
          <table className="compare"><thead><tr><th>Set</th><th>Subset</th><th>n</th><th>Predicted shortfall</th><th>Realised</th><th>Predicted (all-liquid)</th><th>Realised (all-liquid)</th></tr></thead>
            <tbody>{r.riskCalibration.filter(x => x.method === 'planner (α=5%)' && (x.subset === 'all' || x.subset.startsWith('lock'))).map(x => (
              <tr key={x.set + x.subset}><td>{x.set}</td><td>{x.subset}</td><td>{x.n}</td><td>{pct(x.predictedShortfall)}</td><td>{pct(x.realizedShortfall)}</td><td>{pct(x.predictedLiquid)}</td><td>{pct(x.realizedLiquid)}</td></tr>
            ))}</tbody></table>
        </section>
      )}
      <section className="panel">
        <h4>Ablations and the declared-obligation capability (base)</h4>
        <DecisionTable rows={dec('base', 'with declared obligation')} />
      </section>
      <section className="panel">
        <h4>Sparse history (60 days): fallback</h4>
        <DecisionTable rows={dec('sparse-60d', 'all')} />
      </section>
    </main>
  )
}

function DecisionTable({ rows }: { rows: DecisionRow[] }) {
  return (
    <table className="compare">
      <thead><tr><th>Method</th><th>n</th><th>Locks</th><th>Mean interest</th><th>vs liquid</th><th>Shortfall freq.</th><th>Excess vs liquid</th><th>Severity</th><th>With recourse</th></tr></thead>
      <tbody>{rows.map(d => (
        <tr key={d.method} className={d.method === 'planner (α=5%)' ? 'hl' : ''}>
          <td>{d.method}</td><td>{d.n}</td><td>{pct(d.lockedShare, 0)}</td><td>{money(d.meanGrossInterest)}</td><td>{money(d.meanUpliftVsLiquid)}</td>
          <td>{pct(d.shortfallFreq)} ± {pct(d.shortfallCi95)}</td><td>{pct(d.excessShortfallVsLiquid)}</td><td>{money(d.severityGivenShortfall)}</td><td>{money(d.meanGrossWithRecourse)}</td>
        </tr>
      ))}</tbody>
    </table>
  )
}

const order = (m: string) => { const i = MAIN.indexOf(m); return i < 0 ? 100 + m.length : i }

const SETTINGS: { method: string; label: string; tol: number | null }[] = [
  { method: 'all liquid', label: 'Keep everything liquid', tol: null },
  { method: 'baseline: 6-month reserve + 1 FD', label: 'Rule: 6-month reserve + 1 FD', tol: null },
  { method: 'baseline: 3-month reserve + 1 FD', label: 'Rule: 3-month reserve + 1 FD', tol: null },
  { method: 'planner (α=1%)', label: 'Planner, 1% requested', tol: 0.01 },
  { method: 'planner (α=2%)', label: 'Planner, 2% requested', tol: 0.02 },
  { method: 'planner (α=5%)', label: 'Planner, 5% requested (default)', tol: 0.05 },
  { method: 'planner (α=10%)', label: 'Planner, 10% requested', tol: 0.1 },
]

/** Requested tolerance (a simulation target) vs. the planner's own estimate vs. what was observed on held-out futures. */
function RiskSettingTable({ r }: { r: EvalResults }) {
  return (
    <section className="panel">
      <h4>Choosing a risk setting: requested tolerance vs. observed shortfalls</h4>
      <p className="muted small-text"><strong>Requested</strong> is the target the customer sets for the simulated chance of dipping below their buffer. <strong>Planner's estimate</strong> is the mean simulated
        risk of the plans it chose (it can exceed the request when staying liquid is already riskier). <strong>Observed</strong> is the share of held-out decisions whose real synthetic future actually dipped below the buffer.</p>
      {['base', 'shifted'].map(set => (
        <table className="compare" key={set}>
          <thead><tr><th>{set === 'base' ? 'Normal regime' : 'Shifted (stress) regime'}</th><th>Requested</th><th>Planner's estimate</th><th>Observed shortfall</th><th>Observed excess vs liquid</th><th>Mean interest</th></tr></thead>
          <tbody>{SETTINGS.map(s => {
            const d = r.decisions.find(x => x.set === set && x.subset === 'all' && x.method === s.method)
            const c = r.riskCalibration?.find(x => x.set === set && x.subset === 'all' && x.method === s.method)
            if (!d) return null
            return (
              <tr key={s.method} className={s.tol === 0.02 || s.tol === 0.05 ? 'hl' : ''}>
                <td>{s.label}</td><td>{s.tol === null ? '—' : pct(s.tol, 0)}</td><td>{c ? pct(c.predictedShortfall) : '—'}</td>
                <td>{pct(d.shortfallFreq)} ± {pct(d.shortfallCi95)}</td><td>{pct(d.excessShortfallVsLiquid)}</td><td>{money(d.meanGrossInterest)}</td>
              </tr>)
          })}</tbody>
        </table>
      ))}
      <p className="small-text">On normal-regime customers, the 2% setting earned less than the 5% default with fewer observed shortfalls, close to the 3-month rule. The 5% default stays the demo setting so published results remain reproducible.</p>
    </section>
  )
}
