import { useEffect, useState, type FormEvent } from 'react'
import QRCode from 'qrcode'
import type { AuditEvent, Me, Mode, Nominee, Profile, TaxSummary } from './api'
import { api, NOMINEE_RELATIONS } from './api'
import { auditTime, date, describe, money, pct } from './format'

const DEMO_ACCOUNTS = [
  { user: 'asha', pw: 'asha-demo-2026', what: 'Customer · salaried, steady surplus' },
  { user: 'ravi', pw: 'ravi-demo-2026', what: 'Customer · freelancer, thin cushion' },
  { user: 'meera', pw: 'meera-demo-2026', what: 'Customer · 45 days of history' },
  { user: 'admin', pw: 'admin-demo-2026', what: 'Admin · customers, deposits report, rates, end-of-day' },
]

export const BRAND = 'FD Planner Bank'

type View = 'signin' | 'register' | 'forgot'

/** Sign in, open an account, or ask for a password-reset link. */
export function SignIn({ mode, onSignedIn, notice }: { mode: Mode | null; onSignedIn: (m: Me) => void; notice?: string | null }) {
  const [view, setView] = useState<View>('signin')
  return (
    <main className="signin">
      <section className="signin-hero">
        <div className="brand"><span className="seal" aria-hidden="true">FD</span><strong>{BRAND}</strong></div>
        <div>
          <h1>Keep what you need <em>liquid.</em><br />Let the rest <em>earn.</em></h1>
          <p>Savings and fixed deposits with a planner that tells you how much to lock, for how long, and what it costs you in risk.
            Interest accrues daily; tax deducted at source is worked out for you.</p>
        </div>
        <span className="fine">{mode?.mode === 'demo'
          ? 'Demo mode: fictional customers on synthetic data, simulated business date.'
          : 'Ledger on SQL Server · sign-in by ASP.NET Core Identity · business date follows the calendar (India).'}</span>
      </section>
      <section className="signin-side">
        {notice && <p className="notice" role="status">{notice}</p>}
        {mode?.registration && (
          <nav className="subnav" aria-label="Account">
            <button className={view === 'signin' ? 'tab on' : 'tab'} onClick={() => setView('signin')}>Sign in</button>
            <button className={view === 'register' ? 'tab on' : 'tab'} onClick={() => setView('register')}>Open an account</button>
          </nav>
        )}
        {view === 'signin' && <SignInForm mode={mode} onSignedIn={onSignedIn} onForgot={() => setView('forgot')} />}
        {view === 'register' && <RegisterForm onSignedIn={onSignedIn} />}
        {view === 'forgot' && <ForgotForm onBack={() => setView('signin')} />}
      </section>
    </main>
  )
}

function SignInForm({ mode, onSignedIn, onForgot }: { mode: Mode | null; onSignedIn: (m: Me) => void; onForgot: () => void }) {
  const [username, setUsername] = useState('')
  const [password, setPassword] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [needCode, setNeedCode] = useState(false)
  const submit = async (e: FormEvent) => {
    e.preventDefault(); setBusy(true); setError(null)
    try {
      const r = await api.login(username.trim(), password)
      if ('twoFactorRequired' in r) { setNeedCode(true); setPassword('') } else onSignedIn(r)
    } catch (err) { setError((err as Error).message) } finally { setBusy(false) }
  }
  if (needCode) return <TwoFactorStep onSignedIn={onSignedIn} onCancel={() => setNeedCode(false)} />
  return (
    <>
      <form className="panel" onSubmit={submit}>
        <h2>Sign in</h2>
        <label className="field">Username<input autoComplete="username" value={username} onChange={e => setUsername(e.target.value)} /></label>
        <label className="field">Password<input type="password" autoComplete="current-password" value={password} onChange={e => setPassword(e.target.value)} /></label>
        <button type="submit" disabled={busy || !username || !password}>{busy ? 'Signing in…' : 'Sign in'}</button>
        {error && <p className="error">{error}</p>}
        {mode?.mode === 'live' && <button type="button" className="link" onClick={onForgot}>Forgot your password?</button>}
      </form>
      {mode?.demoAccounts && (
        <div>
          <h4>Demo accounts (fictional), click to fill</h4>
          <div className="accounts">{DEMO_ACCOUNTS.map(a => (
            <button key={a.user} type="button" className="account-chip" onClick={() => { setUsername(a.user); setPassword(a.pw) }}>
              <span className="seal" aria-hidden="true">{a.user[0]}</span>
              <span><b>{a.user}</b><small>{a.what}</small></span>
              <code>{a.pw}</code>
            </button>
          ))}</div>
        </div>
      )}
    </>
  )
}

function RegisterForm({ onSignedIn }: { onSignedIn: (m: Me) => void }) {
  const [f, setF] = useState({ displayName: '', username: '', email: '', dateOfBirth: '', pan: '', password: '', confirm: '' })
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const set = (k: keyof typeof f) => (e: { target: { value: string } }) => setF({ ...f, [k]: e.target.value })
  const mismatch = f.confirm.length > 0 && f.password !== f.confirm
  const submit = async (e: FormEvent) => {
    e.preventDefault(); setBusy(true); setError(null)
    try {
      onSignedIn(await api.register({ username: f.username.trim().toLowerCase(), email: f.email.trim(), displayName: f.displayName.trim(), password: f.password, dateOfBirth: f.dateOfBirth, pan: f.pan.trim().toUpperCase() }))
    } catch (err) { setError((err as Error).message) } finally { setBusy(false) }
  }
  return (
    <form className="panel" onSubmit={submit}>
      <h2>Open a savings account</h2>
      <p className="muted small-text">Free, no minimum balance. Add money once you are in.</p>
      <label className="field">Full name<input autoComplete="name" required maxLength={80} value={f.displayName} onChange={set('displayName')} /></label>
      <div className="fields two-col">
        <label className="field">Username<input autoComplete="username" required pattern="[a-z0-9._\-]{3,32}" title="3 to 32 lower-case letters, digits, . _ or -" value={f.username} onChange={set('username')} /></label>
        <label className="field">E-mail<input type="email" autoComplete="email" required value={f.email} onChange={set('email')} /></label>
        <label className="field">Date of birth<input type="date" required value={f.dateOfBirth} onChange={set('dateOfBirth')} /></label>
        <label className="field">PAN (optional)<input autoComplete="off" maxLength={10} placeholder="ABCDE1234F" value={f.pan} onChange={set('pan')} /></label>
        <label className="field">Password<input type="password" autoComplete="new-password" required minLength={12} value={f.password} onChange={set('password')} /></label>
        <label className="field">Repeat password<input type="password" autoComplete="new-password" required value={f.confirm} onChange={set('confirm')} /></label>
      </div>
      <p className="muted small-text">At least 12 characters; a few unrelated words make a strong password. Without a PAN, TDS on fixed-deposit interest is deducted at 20% instead of 10%.</p>
      {mismatch && <p className="error">The passwords do not match.</p>}
      <button type="submit" disabled={busy || mismatch}>{busy ? 'Opening account…' : 'Open account'}</button>
      {error && <p className="error">{error}</p>}
    </form>
  )
}

function ForgotForm({ onBack }: { onBack: () => void }) {
  const [email, setEmail] = useState('')
  const [done, setDone] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const submit = async (e: FormEvent) => {
    e.preventDefault(); setBusy(true); setError(null)
    try { setDone((await api.forgotPassword(email.trim())).message) } catch (err) { setError((err as Error).message) } finally { setBusy(false) }
  }
  return (
    <form className="panel" onSubmit={submit}>
      <h2>Reset your password</h2>
      {done ? <p>{done}</p> : <>
        <p className="muted small-text">Enter the e-mail address on your account. We will send a link to choose a new password.</p>
        <label className="field">E-mail<input type="email" autoComplete="email" required value={email} onChange={e => setEmail(e.target.value)} /></label>
        <button type="submit" disabled={busy || !email}>{busy ? 'Sending…' : 'Send reset link'}</button>
      </>}
      {error && <p className="error">{error}</p>}
      <button type="button" className="link" onClick={onBack}>Back to sign in</button>
    </form>
  )
}

/** Landing page of the e-mailed link: /reset-password?email=…&token=… */
/** Second sign-in step: a 6-digit authenticator code, or a one-time recovery code. */
function TwoFactorStep({ onSignedIn, onCancel }: { onSignedIn: (m: Me) => void; onCancel: () => void }) {
  const [code, setCode] = useState('')
  const [recovery, setRecovery] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const submit = async (e: FormEvent) => {
    e.preventDefault(); setBusy(true); setError(null)
    try { onSignedIn(await (recovery ? api.login2fa('', code.trim()) : api.login2fa(code.trim()))) } catch (err) { setError((err as Error).message) } finally { setBusy(false) }
  }
  return (
    <form className="panel" onSubmit={submit}>
      <h2>Two-step sign-in</h2>
      <p className="muted">{recovery ? 'Enter one of the recovery codes you saved. Each works once.' : 'Enter the 6-digit code from your authenticator app.'}</p>
      <label className="field">{recovery ? 'Recovery code' : 'Code'}
        <input autoFocus autoComplete="one-time-code" inputMode={recovery ? 'text' : 'numeric'} value={code} onChange={e => setCode(e.target.value)} /></label>
      <button type="submit" disabled={busy || !code.trim()}>{busy ? 'Checking…' : 'Verify and sign in'}</button>
      {error && <p className="error">{error}</p>}
      <div className="row">
        <button type="button" className="link" onClick={() => { setRecovery(!recovery); setCode(''); setError(null) }}>{recovery ? 'Use the authenticator code' : 'Use a recovery code instead'}</button>
        <button type="button" className="link" onClick={onCancel}>Back</button>
      </div>
    </form>
  )
}

/** Landing page for the link in the welcome e-mail. */
export function ConfirmEmail() {
  const q = new URLSearchParams(window.location.search)
  const [state, setState] = useState<'working' | 'done' | string>('working')
  useEffect(() => {
    let live = true
    api.confirmEmail(q.get('userId') ?? '', q.get('token') ?? '').then(() => { if (live) setState('done') }, e => { if (live) setState((e as Error).message) })
    return () => { live = false }
  }, []) // eslint-disable-line react-hooks/exhaustive-deps
  return (
    <main className="signin">
      <section className="signin-hero">
        <div className="brand"><span className="seal" aria-hidden="true">FD</span><strong>{BRAND}</strong></div>
        <div><h1>Confirm your <em>e-mail.</em></h1></div>
        <span className="fine">We use this address for password resets and account notices.</span>
      </section>
      <section className="signin-side">
        <div className="panel">
          <h2>E-mail confirmation</h2>
          {state === 'working' && <p className="muted">Checking the link…</p>}
          {state === 'done' && <p>Your e-mail address is confirmed. <a href="/">Continue to your account</a></p>}
          {state !== 'working' && state !== 'done' && <p className="error">{state} <a href="/">Sign in</a></p>}
        </div>
      </section>
    </main>
  )
}

export function ResetPassword() {
  const q = new URLSearchParams(window.location.search)
  const email = q.get('email') ?? '', token = q.get('token') ?? ''
  const [pw, setPw] = useState('')
  const [confirm, setConfirm] = useState('')
  const [done, setDone] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const submit = async (e: FormEvent) => {
    e.preventDefault(); setBusy(true); setError(null)
    try { await api.resetPassword(email, token, pw); setDone(true) } catch (err) { setError((err as Error).message) } finally { setBusy(false) }
  }
  return (
    <main className="signin">
      <section className="signin-hero">
        <div className="brand"><span className="seal" aria-hidden="true">FD</span><strong>{BRAND}</strong></div>
        <div><h1>Choose a new <em>password.</em></h1></div>
        <span className="fine">The link works once and expires after one day.</span>
      </section>
      <section className="signin-side">
        <form className="panel" onSubmit={submit}>
          <h2>New password for {email || 'your account'}</h2>
          {done ? <p>Your password has been changed. <a href="/">Sign in</a></p> : <>
            <label className="field">New password<input type="password" autoComplete="new-password" required minLength={12} value={pw} onChange={e => setPw(e.target.value)} /></label>
            <label className="field">Repeat new password<input type="password" autoComplete="new-password" required value={confirm} onChange={e => setConfirm(e.target.value)} /></label>
            {confirm && pw !== confirm && <p className="error">The passwords do not match.</p>}
            <button type="submit" disabled={busy || !token || pw !== confirm}>{busy ? 'Saving…' : 'Set new password'}</button>
          </>}
          {!token && <p className="error">This link is incomplete. Request a new one from the sign-in page.</p>}
          {error && <p className="error">{error} <a href="/">Back to sign in</a></p>}
        </form>
      </section>
    </main>
  )
}

/** KYC details used for TDS, the customer's TDS position this financial year, and password change. */
export function ProfilePanel({ customerId, refreshKey }: { customerId: string; refreshKey: string }) {
  const [p, setP] = useState<Profile | null>(null)
  const [tax, setTax] = useState<TaxSummary | null>(null)
  const [pan, setPan] = useState('')
  const [dob, setDob] = useState('')
  const [msg, setMsg] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  useEffect(() => {
    let live = true
    Promise.all([api.profile(customerId), api.tax(customerId)]).then(([pr, tx]) => {
      if (!live) return
      setP(pr); setTax(tx); setDob(pr.dateOfBirth ?? '')
    }, e => { if (live) setError((e as Error).message) })
    return () => { live = false }
  }, [customerId, refreshKey])
  const save = async (body: { pan?: string; dateOfBirth?: string; declaration15GH?: boolean }, ok: string) => {
    setBusy(true); setError(null); setMsg(null)
    try {
      const pr = await api.updateProfile(customerId, body)
      setP(pr); setPan(''); setTax(await api.tax(customerId)); setMsg(ok)
    } catch (e) { setError((e as Error).message) } finally { setBusy(false) }
  }
  if (!p || !tax) return error ? <section className="panel"><p className="error">{error}</p></section> : null
  return (
    <section className="panel">
      <h4>Tax on fixed-deposit interest · {tax.financialYearLabel}</h4>
      <div className="stat-row">
        <div className="stat"><span>FD interest paid</span><strong>{money(tax.fdInterestPaid)}</strong></div>
        <div className="stat"><span>TDS deducted</span><strong>{money(tax.tdsDeducted)}</strong></div>
      </div>
      <p className="small-text">Interest certificate:{' '}
        <a className="link" href={api.certificateUrl(customerId, tax.financialYear)} target="_blank" rel="noreferrer">{tax.financialYearLabel}</a>{' · '}
        <a className="link" href={api.certificateUrl(customerId, tax.financialYear - 1)} target="_blank" rel="noreferrer">previous year</a></p>
      <p className="muted small-text">
        {tax.declaration15GH
          ? `Form ${tax.senior ? '15H' : '15G'} declared for ${tax.financialYearLabel}: no TDS this year.`
          : `No TDS until your FD interest this year passes ${money(tax.threshold)}${tax.senior ? ' (senior citizen)' : ''}; then ${pct(tax.rate, 0)} on the year's interest${tax.panOnFile ? '' : ' (20% because no PAN is on file)'}.`}
        {' '}Savings-account interest has no TDS but is still taxable income.</p>
      {tax.records.length > 0 && (
        <table className="txns"><tbody>{tax.records.map(r => (
          <tr key={r.id}><td>{date(r.date)}</td><td>{r.depositId} interest {money(r.interest)}</td><td className={r.tds > 0 ? 'neg' : ''}>{r.tds > 0 ? `−${money(r.tds)}` : '—'}</td></tr>
        ))}</tbody></table>
      )}

      <h4>Your details</h4>
      <dl className="kv">
        <div><dt>Customer since</dt><dd>{p.openedOn ? date(p.openedOn) : '—'}</dd></div>
        <div><dt>PAN</dt><dd>{p.panMasked ?? 'not on file'}</dd></div>
        <div><dt>Date of birth</dt><dd>{p.dateOfBirth ? date(p.dateOfBirth) : 'not on file'}</dd></div>
      </dl>
      <div className="fields">
        <label className="field">{p.panMasked ? 'Correct PAN' : 'Add PAN'}<input maxLength={10} placeholder="ABCDE1234F" value={pan} onChange={e => setPan(e.target.value.toUpperCase())} /></label>
        <button className="ghost" disabled={busy || pan.length !== 10} onClick={() => save({ pan }, 'PAN saved. TDS will use the 10% rate.')}>Save PAN</button>
      </div>
      <div className="fields">
        <label className="field">Date of birth<input type="date" value={dob} onChange={e => setDob(e.target.value)} /></label>
        <button className="ghost" disabled={busy || !dob || dob === p.dateOfBirth} onClick={() => save({ dateOfBirth: dob }, 'Date of birth saved.')}>Save</button>
      </div>
      <NomineeForm customerId={customerId} nominee={p.nominee} onSaved={(pr, ok) => { setP(pr); setMsg(ok); setError(null) }} />
      <label className="check"><input type="checkbox" checked={p.declaration15GH} disabled={busy}
        onChange={e => save({ declaration15GH: e.target.checked }, e.target.checked ? 'Declaration recorded for this financial year.' : 'Declaration withdrawn.')} />
        <span>I declare (Form {tax.senior ? '15H' : '15G'}) that my income for {tax.financialYearLabel} is below the taxable limit, so no TDS should be deducted.
          <span className="muted small-text"> A false declaration is an offence under the Income-tax Act.</span></span></label>
      {msg && <p className="ok small-text">{msg}</p>}
      {error && <p className="error">{error}</p>}
    </section>
  )
}

function ChangePassword() {
  const [open, setOpen] = useState(false)
  const [cur, setCur] = useState('')
  const [pw, setPw] = useState('')
  const [msg, setMsg] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const submit = async (e: FormEvent) => {
    e.preventDefault(); setBusy(true); setError(null); setMsg(null)
    try { await api.changePassword(cur, pw); setCur(''); setPw(''); setMsg('Password changed.') } catch (err) { setError((err as Error).message) } finally { setBusy(false) }
  }
  if (!open) return <button className="link" onClick={() => setOpen(true)}>Change password…</button>
  return (
    <form onSubmit={submit} className="expenses">
      <h4>Change password</h4>
      <div className="fields">
        <label className="field">Current password<input type="password" autoComplete="current-password" required value={cur} onChange={e => setCur(e.target.value)} /></label>
        <label className="field">New password<input type="password" autoComplete="new-password" required minLength={12} value={pw} onChange={e => setPw(e.target.value)} /></label>
      </div>
      <div className="row"><button type="submit" disabled={busy}>Change password</button><button type="button" className="ghost" onClick={() => setOpen(false)}>Cancel</button></div>
      {msg && <p className="ok small-text">{msg}</p>}
      {error && <p className="error">{error}</p>}
    </form>
  )
}

/** E-mail confirmation status, two-factor sign-in, password change and recent security activity. */
export function SecurityPanel({ me, onMe }: { me: Me; onMe: (m: Me) => void }) {
  const [setup, setSetup] = useState<{ sharedKey: string; authenticatorUri: string } | null>(null)
  const [code, setCode] = useState('')
  const [pw, setPw] = useState('')
  const [codes, setCodes] = useState<string[] | null>(null)
  const [qr, setQr] = useState<string | null>(null)
  useEffect(() => {
    let live = true
    if (setup) QRCode.toDataURL(setup.authenticatorUri, { margin: 1, width: 360 }).then(u => { if (live) setQr(u) }, () => {})
    return () => { live = false }
  }, [setup])
  const [activity, setActivity] = useState<AuditEvent[] | null>(null)
  const [msg, setMsg] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const run = async (f: () => Promise<void>) => {
    setBusy(true); setError(null); setMsg(null)
    try { await f(); onMe(await api.me()) } catch (err) { setError((err as Error).message) } finally { setBusy(false) }
  }
  useEffect(() => {
    let live = true
    api.activity().then(a => { if (live) setActivity(a) }, () => {})
    return () => { live = false }
  }, [me.twoFactorEnabled, me.emailConfirmed])
  return (
    <section className="panel profile">
      <h3>Sign-in &amp; security</h3>
      {me.email && (me.emailConfirmed
        ? <p className="small-text">E-mail <b>{me.email}</b> <span className="pill pill-on">confirmed</span></p>
        : <p className="small-text">E-mail <b>{me.email}</b> is not confirmed yet. <button className="link" disabled={busy}
            onClick={() => run(async () => setMsg((await api.resendConfirmation()).message))}>Send the link again</button></p>)}

      <h4>Two-step sign-in</h4>
      {me.twoFactorEnabled ? <>
        <p className="small-text"><span className="pill pill-on">On</span> Signing in needs your password and a code from your authenticator app.</p>
        <label className="field">Password, to turn off or get new recovery codes
          <input type="password" autoComplete="current-password" value={pw} onChange={e => setPw(e.target.value)} /></label>
        <div className="row">
          <button className="ghost" disabled={busy || !pw} onClick={() => run(async () => { setCodes((await api.newRecoveryCodes(pw)).recoveryCodes); setPw('') })}>New recovery codes</button>
          <button className="ghost" disabled={busy || !pw} onClick={() => run(async () => { await api.disable2fa(pw); setPw(''); setCodes(null); setMsg('Two-step sign-in is off.') })}>Turn off</button>
        </div>
      </> : setup ? <>
        <ol className="small-text steps">
          <li>In an authenticator app (Google Authenticator, Microsoft Authenticator, 1Password…), scan the QR code, or add the key by hand.</li>
          <li>Key: <code className="key">{setup.sharedKey}</code> (time-based, 6 digits). <a href={setup.authenticatorUri}>Open setup link</a></li>
          <li>Enter the code the app shows.</li>
        </ol>
        {qr && <img className="qr" src={qr} alt="QR code for your authenticator app" width={180} height={180} />}
        <div className="row">
          <input aria-label="Authenticator code" inputMode="numeric" autoComplete="one-time-code" placeholder="123456" value={code} onChange={e => setCode(e.target.value)} />
          <button disabled={busy || code.trim().length < 6} onClick={() => run(async () => { setCodes((await api.enable2fa(code.trim())).recoveryCodes); setSetup(null); setCode('') })}>Turn on</button>
          <button className="ghost" onClick={() => setSetup(null)}>Cancel</button>
        </div>
      </> : <>
        <p className="small-text muted">Off. Add a code from your phone to every sign-in, so a stolen password alone cannot open your account.</p>
        <button className="ghost" disabled={busy} onClick={() => run(async () => setSetup(await api.setup2fa()))}>Set up two-step sign-in…</button>
      </>}
      {codes && (
        <div className="recovery">
          <p className="small-text"><b>Save these recovery codes now.</b> Each signs you in once if you lose your phone. They will not be shown again.</p>
          <pre>{codes.join('\n')}</pre>
          <button className="link" onClick={() => setCodes(null)}>I have saved them</button>
        </div>
      )}
      {msg && <p className="ok small-text">{msg}</p>}
      {error && <p className="error">{error}</p>}
      <ChangePassword />
      <div className="row">
        <button className="link" disabled={busy} onClick={() => run(async () => { await api.signOutEverywhere(); setMsg('Signed out on every other device (within a minute). This session continues.') })}>Sign out everywhere else</button>
      </div>

      {me.customerId && <CloseAccount customerId={me.customerId} />}

      {activity && activity.length > 0 && <>
        <h4>Recent activity</h4>
        <table className="txns small-text"><tbody>{activity.slice(0, 8).map(a => (
          <tr key={a.id}><td>{auditTime(a.utc)}</td>
            <td>{describe(a)}{!a.success && <span className="error"> · failed</span>}</td><td className="muted">{a.ip}</td></tr>
        ))}</tbody></table>
      </>}
    </section>
  )
}

/** Nomination for the savings account and its deposits; a minor nominee needs a guardian. */
function NomineeForm({ customerId, nominee, onSaved }: { customerId: string; nominee: Nominee | null; onSaved: (p: Profile, msg: string) => void }) {
  const [open, setOpen] = useState(false)
  const [name, setName] = useState(nominee?.name ?? '')
  const [relation, setRelation] = useState(nominee?.relation ?? NOMINEE_RELATIONS[0])
  const [dob, setDob] = useState(nominee?.dateOfBirth ?? '')
  const [guardian, setGuardian] = useState(nominee?.guardian ?? '')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  // Client hint only; the server decides with the business date.
  const [adultCutoff] = useState(() => { const d = new Date(); d.setFullYear(d.getFullYear() - 18); return d.toISOString().slice(0, 10) })
  const minor = dob !== '' && dob > adultCutoff
  const send = async (body: Parameters<typeof api.setNominee>[1], ok: string) => {
    setBusy(true); setError(null)
    try { onSaved(await api.setNominee(customerId, body), ok); setOpen(false) } catch (e) { setError((e as Error).message) } finally { setBusy(false) }
  }
  return (
    <>
      <h4>Nominee</h4>
      {nominee
        ? <p className="small-text">{nominee.name} · {nominee.relation} · born {date(nominee.dateOfBirth)}{nominee.guardian ? ` · guardian ${nominee.guardian}` : ''}</p>
        : <p className="small-text muted">No nominee. A nominee receives your savings and deposits without a succession certificate.</p>}
      {!open ? <button className="link" onClick={() => setOpen(true)}>{nominee ? 'Change or cancel nominee…' : 'Add a nominee…'}</button> : (
        <form className="expenses" onSubmit={e => { e.preventDefault(); send({ name, relation, dateOfBirth: dob, guardian: minor ? guardian : '' }, 'Nominee saved.') }}>
          <div className="fields two-col">
            <label className="field">Full name<input required value={name} onChange={e => setName(e.target.value)} /></label>
            <label className="field">Relationship<select value={relation} onChange={e => setRelation(e.target.value)}>{NOMINEE_RELATIONS.map(r => <option key={r}>{r}</option>)}</select></label>
            <label className="field">Date of birth<input type="date" required value={dob} onChange={e => setDob(e.target.value)} /></label>
            {minor && <label className="field">Guardian (nominee is under 18)<input required value={guardian} onChange={e => setGuardian(e.target.value)} /></label>}
          </div>
          <div className="row">
            <button type="submit" disabled={busy}>Save nominee</button>
            {nominee && <button type="button" className="ghost" disabled={busy} onClick={() => send({ name: '' }, 'Nomination cancelled.')}>Cancel nomination</button>}
            <button type="button" className="ghost" onClick={() => setOpen(false)}>Close</button>
          </div>
          {error && <p className="error">{error}</p>}
        </form>
      )}
    </>
  )
}

/** Closing the account: zero balance, no active deposit, password and an explicit tick. */
function CloseAccount({ customerId }: { customerId: string }) {
  const [open, setOpen] = useState(false)
  const [pw, setPw] = useState('')
  const [sure, setSure] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const close = async () => {
    setBusy(true); setError(null)
    try { await api.closeAccount(customerId, pw); window.location.href = '/' } catch (e) { setError((e as Error).message) } finally { setBusy(false) }
  }
  return (
    <>
      <h4>Close account</h4>
      {!open ? <button className="link" onClick={() => setOpen(true)}>Close my account…</button> : <div className="expenses">
        <p className="small-text">Withdraw your balance and close or wait for every fixed deposit first. After closing you cannot sign in;
          the bank keeps your records and can send statements on request.</p>
        <label className="field">Password<input type="password" autoComplete="current-password" value={pw} onChange={e => setPw(e.target.value)} /></label>
        <label className="check"><input type="checkbox" checked={sure} onChange={e => setSure(e.target.checked)} /><span>I want to close account {customerId}.</span></label>
        <div className="row">
          <button className="danger" disabled={busy || !sure || !pw} onClick={close}>Close account</button>
          <button className="ghost" onClick={() => setOpen(false)}>Cancel</button>
        </div>
        {error && <p className="error">{error}</p>}
      </div>}
    </>
  )
}

/**
 * Signs the user out after `minutes` without keyboard, pointer or scroll input, with a one-minute warning. Measured in the
 * browser because background refreshes (the clock poll) would otherwise keep the server session alive.
 */
export function IdleGuard({ minutes, onTimeout }: { minutes: number; onTimeout: () => void }) {
  const [left, setLeft] = useState<number | null>(null)
  useEffect(() => {
    let last = Date.now()
    const touch = () => { last = Date.now(); setLeft(null) }
    const events = ['pointerdown', 'keydown', 'wheel', 'touchstart'] as const
    events.forEach(e => window.addEventListener(e, touch, { passive: true }))
    const id = window.setInterval(() => {
      const remaining = minutes * 60_000 - (Date.now() - last)
      if (remaining <= 0) { window.clearInterval(id); onTimeout() }
      else if (remaining <= 60_000) setLeft(Math.ceil(remaining / 1000))
    }, 1000)
    return () => { window.clearInterval(id); events.forEach(e => window.removeEventListener(e, touch)) }
  }, [minutes, onTimeout])
  if (left == null) return null
  return (
    <div className="idle-warning" role="alertdialog" aria-live="assertive">
      For your security you will be signed out in {left} s. <button onClick={() => { setLeft(null); api.me().catch(() => {}) }}>Stay signed in</button>
    </div>
  )
}
