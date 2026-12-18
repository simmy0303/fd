import type { AuditEvent } from './api'
const inr = new Intl.NumberFormat('en-IN', { style: 'currency', currency: 'INR', maximumFractionDigits: 0 })
export const money = (x: number) => inr.format(Math.round(x))
export const signedMoney = (x: number) => (x > 0 ? '+' : x < 0 ? '−' : '') + inr.format(Math.abs(Math.round(x)))
export const pct = (p: number, digits = 1) => `${(p * 100).toFixed(digits)}%`
export const date = (iso: string | null | undefined) =>
  iso ? new Date(iso + 'T00:00:00').toLocaleDateString('en-IN', { day: 'numeric', month: 'short', year: 'numeric' }) : '—'
// Local-date arithmetic (toISOString would shift dates in UTC+ time zones).
const iso = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
export const addDays = (s: string, days: number) => { const d = new Date(s + 'T00:00:00'); d.setDate(d.getDate() + days); return iso(d) }
export const addMonths = (s: string, months: number) => { const d = new Date(s + 'T00:00:00'); d.setMonth(d.getMonth() + months); return iso(d) }

/** Plain-language label for an audit action. */
export function describe(a: AuditEvent): string {
  const m = a.action.match(/^(POST|PUT|DELETE) \/api\/(?:customers\/\{id\}|admin)\/(.+)$/)
  if (!m) return a.action.charAt(0).toUpperCase() + a.action.slice(1)
  const route: Record<string, string> = {
    'cash/deposit': 'Cash deposit', 'cash/withdraw': 'Cash withdrawal', 'deposits/quote': 'FD quote', 'deposits/quote-plan': 'Plan quote',
    'deposits/confirm': 'FD booking', 'deposits/{fdId}/break': 'Early FD withdrawal', plan: 'Plan computed', profile: 'Profile updated',
    nominee: 'Nominee changed', 'deposits/{fdId}/instruction': 'Maturity instruction changed', close: 'Account closed', 'customers/{id}/block': 'Sign-in blocked or restored',
    rates: 'Rate card published', 'jobs/end-of-day': 'End-of-day run', settle: 'Settlement', 'clock/advance': 'Clock advanced', 'demo/reset': 'Demo reset',
  }
  return route[m[2]] ?? `${m[1]} ${m[2]}`
}

/** Audit timestamps are stored in UTC without a zone marker; read them as UTC, show them in the viewer's time. */
export const auditTime = (utc: string, withSeconds = false) =>
  new Date(/[zZ]|[+-]\d\d:\d\d$/.test(utc) ? utc : utc + 'Z').toLocaleString('en-IN', { dateStyle: 'medium', timeStyle: withSeconds ? 'medium' : 'short' })
