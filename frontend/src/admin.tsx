import { useEffect, useState } from 'react'
import type { AuditEvent, CustomerAccount, DepositReport, FdValuation, JobRun, TdsRecord } from './api'
import { api } from './api'
import { auditTime, date, describe, money, pct } from './format'

/** Admin panel: total deposits report, all customers, all FDs (from the SQL in sql/), and end-of-day job history. */
export function AdminReports() {
  const [view, setView] = useState<'report' | 'deposits' | 'jobs' | 'tds' | 'audit'>('report')
  const [report, setReport] = useState<DepositReport | null>(null)
  const [deposits, setDeposits] = useState<FdValuation[] | null>(null)
  const [status, setStatus] = useState('Active')
  const [jobs, setJobs] = useState<JobRun[] | null>(null)
  const [tds, setTds] = useState<{ financialYear: number; records: TdsRecord[] } | null>(null)
  const [audit, setAudit] = useState<AuditEvent[] | null>(null)
  const [managing, setManaging] = useState<string | null>(null)
  const [actor, setActor] = useState('')
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    let live = true
    const fail = (e: unknown) => { if (live) setError((e as Error).message) }
    if (view === 'report') api.report().then(r => { if (live) setReport(r) }, fail)
    if (view === 'deposits') api.deposits(status || null).then(r => { if (live) setDeposits(r) }, fail)
    if (view === 'jobs') api.jobs().then(r => { if (live) setJobs(r) }, fail)
    if (view === 'tds') api.tds().then(r => { if (live) setTds(r) }, fail)
    if (view === 'audit') api.audit('').then(r => { if (live) setAudit(r) }, fail)
    return () => { live = false }
  }, [view, status])

  return (
    <section className="panel">
      <nav className="subnav">
        <button className={view === 'report' ? 'tab on' : 'tab'} onClick={() => setView('report')}>Customers &amp; total deposits</button>
        <button className={view === 'deposits' ? 'tab on' : 'tab'} onClick={() => setView('deposits')}>Fixed deposits</button>
        <button className={view === 'jobs' ? 'tab on' : 'tab'} onClick={() => setView('jobs')}>End-of-day runs</button>
        <button className={view === 'tds' ? 'tab on' : 'tab'} onClick={() => setView('tds')}>TDS register</button>
        <button className={view === 'audit' ? 'tab on' : 'tab'} onClick={() => setView('audit')}>Audit log</button>
      </nav>
      {view === 'audit' && (
        <>
          <h2>Audit log</h2>
          <p className="muted">Sign-ins, account and security changes, and every request that moves money or changes bank settings, with its outcome. Append-only.</p>
          <form className="row" onSubmit={e => { e.preventDefault(); api.audit(actor.trim()).then(setAudit, err => setError((err as Error).message)) }}>
            <input aria-label="Filter by username" placeholder="Username (blank = everyone)" value={actor} onChange={e => setActor(e.target.value)} />
            <button type="submit" className="ghost">Filter</button>
          </form>
          {audit && (audit.length === 0 ? <p className="muted">No events.</p> : (
            <table className="compare">
              <thead><tr><th>When</th><th>User</th><th>Action</th><th>Target</th><th>Result</th><th>IP</th></tr></thead>
              <tbody>{audit.map(a => (
                <tr key={a.id}><td>{auditTime(a.utc, true)}</td><td>{a.actor}</td>
                  <td title={a.detail ?? ''}>{describe(a)}</td><td>{a.target}</td>
                  <td><span className={`pill ${a.success ? 'pill-on' : 'pill-warn'}`}>{a.success ? 'ok' : 'failed'}</span></td><td className="muted">{a.ip}</td></tr>
              ))}</tbody>
            </table>
          ))}
        </>
      )}
      {view === 'tds' && tds && (
        <>
          <h2>TDS register · FY {tds.financialYear}-{String((tds.financialYear + 1) % 100).padStart(2, '0')}</h2>
          <p className="muted">Tax deducted at source on FD interest (Income-tax Act 2025 s.393(1)). Deducted {money(tds.records.reduce((a, r) => a + r.tds, 0))} on
            {' '}{money(tds.records.reduce((a, r) => a + r.interest, 0))} of interest paid. Deposit with the government and report quarterly (Form 26Q).</p>
          {tds.records.length === 0 ? <p className="muted">No FD interest paid this financial year yet.</p> : (
            <table className="compare">
              <thead><tr><th>Date</th><th>Customer</th><th>Deposit</th><th>Interest</th><th>Rate</th><th>TDS</th><th>Basis</th></tr></thead>
              <tbody>{tds.records.map(r => (
                <tr key={r.id}><td>{date(r.date)}</td><td>{r.customerId}</td><td>{r.depositId}</td><td>{money(r.interest)}</td><td>{pct(r.rate, 0)}</td><td>{money(r.tds)}</td><td className="small-text muted">{r.basis}</td></tr>
              ))}</tbody>
            </table>
          )}
        </>
      )}
      {error && <p className="error">{error}</p>}

      {managing && <CustomerAccess id={managing} onClose={() => setManaging(null)} />}
      {view === 'report' && report && (
        <>
          <h2>Total deposits report</h2>
          <p className="muted">As of {date(report.asOf)} · {report.totals.customers} customers</p>
          <div className="stat-row">
            <div className="stat lead"><span>Total deposits</span><strong>{money(report.totals.totalDeposits)}</strong></div>
            <div className="stat"><span>Savings balances</span><strong>{money(report.totals.savingsBalance)}</strong></div>
            <div className="stat"><span>Active FDs · {report.totals.activeFdCount}</span><strong>{money(report.totals.activeFdPrincipal)}</strong></div>
            <div className="stat"><span>FD value at maturity</span><strong>{money(report.totals.activeFdMaturityValue)}</strong></div>
            <div className="stat"><span>FD interest accrued</span><strong>{money(report.totals.activeFdAccruedInterest)}</strong></div>
            <div className="stat"><span>Savings interest credited</span><strong>{money(report.totals.savingsInterestCredited)}</strong></div>
          </div>
          <table className="compare">
            <thead><tr><th>Customer</th><th>Access</th><th>Savings</th><th>Active FDs</th><th>FD principal</th><th>FD maturity value</th><th>FD interest accrued</th><th>Savings interest credited</th><th>Total deposits</th><th>Last activity</th></tr></thead>
            <tbody>{report.customers.map(c => (
              <tr key={c.customerId}><td>{c.name}<br /><span className="muted">{c.customerId}</span></td>
                <td><button className="link" onClick={() => setManaging(c.customerId)}>Manage…</button></td><td>{money(c.savingsBalance)}</td><td>{c.activeFdCount}</td>
                <td>{money(c.activeFdPrincipal)}</td><td>{money(c.activeFdMaturityValue)}</td><td>{money(c.activeFdAccruedInterest)}</td><td>{money(c.savingsInterestCredited)}</td>
                <td><strong>{money(c.totalDeposits)}</strong></td><td>{c.lastTransactionDate ? date(c.lastTransactionDate) : '—'}</td></tr>
            ))}</tbody>
          </table>
          {report.byProduct.length > 0 && (
            <table className="compare">
              <thead><tr><th>Active FDs by product</th><th>Count</th><th>Principal</th><th>Maturity value</th></tr></thead>
              <tbody>{report.byProduct.map(p => <tr key={p.productCode}><td>{p.productCode}</td><td>{p.count}</td><td>{money(p.principal)}</td><td>{money(p.maturityValue)}</td></tr>)}</tbody>
            </table>
          )}
          <p className="muted small-text">Computed in SQL Server by <code>sql/customer_deposit_summary.sql</code> (joins and aggregations over Customers, Deposits, InterestCredits, LedgerEntries).</p>
        </>
      )}

      {view === 'deposits' && (
        <>
          <label className="field">Status
            <select value={status} onChange={e => setStatus(e.target.value)}>
              <option value="Active">Active</option><option value="Matured">Matured</option><option value="Closed">Closed early</option><option value="">All</option>
            </select>
          </label>
          {deposits && (deposits.length === 0 ? <p className="muted">No deposits with this status.</p> : (
            <table className="compare">
              <thead><tr><th>Deposit</th><th>Customer</th><th>Principal</th><th>Rate</th><th>Start → maturity</th><th>Held</th><th>Maturity value (SQL)</th><th>Booked value</th><th>Accrued to date</th><th>Paid</th></tr></thead>
              <tbody>{deposits.map(d => (
                <tr key={d.depositId}><td>{d.depositId}<br /><span className="muted">{d.productCode} · {d.status}</span></td><td>{d.customerName}</td><td>{money(d.principal)}</td>
                  <td>{pct(d.annualRate, 2)}</td><td>{date(d.startDate)} → {date(d.maturityDate)}</td><td>{d.daysHeld}/{d.termDays} days</td>
                  <td>{money(d.computedMaturityValue)}</td><td className={d.computedMaturityValue === d.storedMaturityValue ? '' : 'neg'}>{money(d.storedMaturityValue)}</td>
                  <td>{money(d.accruedInterestToDate)}</td><td>{d.paidAmount == null ? '—' : money(d.paidAmount)}</td></tr>
              ))}</tbody>
            </table>
          ))}
          <p className="muted small-text">Maturity value and accrued interest are computed in SQL Server by <code>sql/fd_maturity_value.sql</code>, using the same interest convention as the booking engine.</p>
        </>
      )}

      {view === 'jobs' && jobs && (
        <>
          <table className="compare">
            <thead><tr><th>Run</th><th>Trigger</th><th>Started (UTC)</th><th>Business date</th><th>Maturities paid</th><th>Accrual rows</th><th>Interest credits</th><th>Interest credited</th></tr></thead>
            <tbody>{jobs.map(j => (
              <tr key={j.id}><td>#{j.id}</td><td>{j.trigger}</td><td>{j.startedUtc.replace('T', ' ').slice(0, 19)}</td><td>{date(j.businessDate)}</td>
                <td>{j.maturitiesPaid}</td><td>{j.accrualRows}</td><td>{j.interestCredits}</td><td>{money(j.interestCredited)}</td></tr>
            ))}</tbody>
          </table>
          <p className="muted small-text">The end-of-day job runs at startup and then on a schedule (<code>EndOfDay:IntervalMinutes</code>, default 60), after each business-date change, and from “Run end-of-day now”. Daily accrual is <code>sql/interest_accrual.sql</code>.</p>
        </>
      )}
    </section>
  )
}

/** One customer's sign-in and KYC at a glance, with block/restore sign-in (reason kept in the audit log). */
function CustomerAccess({ id, onClose }: { id: string; onClose: () => void }) {
  const [a, setA] = useState<CustomerAccount | null>(null)
  const [reason, setReason] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  useEffect(() => {
    let live = true
    api.customerAccount(id).then(x => { if (live) setA(x) }, e => { if (live) setError((e as Error).message) })
    return () => { live = false }
  }, [id])
  const block = async (blocked: boolean) => {
    setBusy(true); setError(null)
    try { await api.blockCustomer(id, blocked, reason); setReason(''); setA(await api.customerAccount(id)) } catch (e) { setError((e as Error).message) } finally { setBusy(false) }
  }
  return (
    <section className="panel">
      <div className="row"><h3>{a?.profile.name ?? id} <span className="muted">{id}</span></h3><button className="ghost small" onClick={onClose}>Close</button></div>
      {a && <>
        <dl className="kv">
          <div><dt>Username</dt><dd>{a.user?.username ?? 'no sign-in (demo or branch customer)'}</dd></div>
          <div><dt>E-mail</dt><dd>{a.user?.email ?? '—'} {a.user && <span className={`pill ${a.user.emailConfirmed ? 'pill-on' : 'pill-done'}`}>{a.user.emailConfirmed ? 'confirmed' : 'unconfirmed'}</span>}</dd></div>
          <div><dt>Two-step sign-in</dt><dd>{a.user ? (a.user.twoFactorEnabled ? 'on' : 'off') : '—'}</dd></div>
          <div><dt>PAN</dt><dd>{a.profile.panMasked ?? 'not on file'}</dd></div>
          <div><dt>Date of birth</dt><dd>{a.profile.dateOfBirth ? date(a.profile.dateOfBirth) : '—'}</dd></div>
          {a.profile.closedOn && <div><dt>Closed</dt><dd><span className="pill pill-warn">closed {date(a.profile.closedOn)}</span></dd></div>}
          <div><dt>Nominee</dt><dd>{a.profile.nominee ? `${a.profile.nominee.name} (${a.profile.nominee.relation})` : 'none'}</dd></div>
          <div><dt>Sign-in</dt><dd>{!a.user ? '—' : a.user.blocked ? <span className="pill pill-warn">blocked by the bank</span>
            : a.user.lockedUntil ? `locked after failed attempts until ${new Date(a.user.lockedUntil).toLocaleTimeString('en-IN')}` : <span className="pill pill-on">active</span>}</dd></div>
        </dl>
        {a.user && !a.profile.closedOn && (a.user.blocked || a.user.lockedUntil
          ? <button disabled={busy} onClick={() => block(false)}>Restore sign-in</button>
          : <div className="row">
              <input aria-label="Reason for blocking" placeholder="Reason (kept in the audit log)" value={reason} onChange={e => setReason(e.target.value)} />
              <button className="ghost" disabled={busy || reason.trim().length < 5} onClick={() => block(true)}>Block sign-in</button>
            </div>)}
        <p className="muted small-text">Blocking stops new sign-ins at once and ends open sessions within a minute. Money stays in the account.</p>
      </>}
      {error && <p className="error">{error}</p>}
    </section>
  )
}
