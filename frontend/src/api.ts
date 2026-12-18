// Typed client for the .NET API. All money movement goes through quote → confirm.

export interface DepositLeg { productCode: string; tenorMonths: number; annualRate: number; amount: number; maturityDate: string; interest: number; maturityAmount: number }
export interface PlanOption {
  key: string; label: string; deposits: DepositLeg[]; lockedAmount: number; liquidAfterBooking: number; fdInterest: number;
  expectedSavingsInterest: number; expectedGrossInterest: number; shortfallProbability: number; expectedDeficitGivenShortfall: number;
  p95Deficit: number; medianFirstShortfallDate: string | null; lowestMedianBalance: number; summary: string
}
export interface Driver { code: string; title: string; detail: string; values: Record<string, number> }
export interface FrontierPoint { lockedAmount: number; expectedGrossInterest: number; shortfallProbability: number; feasible: boolean; structure: string }
export interface ForecastSummary { horizonDays: number; p05: number; p50: number; p95: number; knownNet: number }
export interface KnownFlow { description: string; amount: number; periodDays: number; nextDate: string }
export interface PlannedExpense { date: string; amount: number; label: string }
export interface PlanResult {
  method: 'scenario-ladder' | 'fallback-rule'; fallbackReason: string | null; asOf: string; horizonDays: number; liquidBalance: number; minBuffer: number;
  maxLockMonths: number; riskTolerance: number; allowedShortfallProbability: number; preferred: PlanOption; alternative: PlanOption | null;
  otherStructure: PlanOption | null; baseline: PlanOption; allLiquid: PlanOption; binding: Driver; drivers: Driver[]; frontier: FrontierPoint[];
  forecasts: ForecastSummary[]; knownObligations: KnownFlow[]; knownIncome: KnownFlow[]; declaredExpenses: PlannedExpense[]; assumptions: string[];
  dispersionMultiplier: number; historyDays: number; scenarioCount: number
}
export interface PlanResponse { advisory: boolean; notice: string; rateCardVersion: number; ignoredExpenses: string[]; plan: PlanResult }
export interface Deposit {
  id: string; productCode: string; tenorMonths: number; annualRate: number; principal: number; startDate: string; maturityDate: string;
  interest: number; maturityAmount: number; status: 'Active' | 'Matured' | 'Closed'; paidOutOn: string | null; paidAmount: number | null; tdsDeducted: number; rateCardVersion: number
  maturityInstruction: MaturityInstruction; renewedFrom: string | null; renewedTo: string | null
}
export type MaturityInstruction = 'payout' | 'renew-principal' | 'renew-all'
export interface Nominee { name: string; relation: string; dateOfBirth: string; guardian: string | null }
export const NOMINEE_RELATIONS = ['Spouse', 'Son', 'Daughter', 'Father', 'Mother', 'Brother', 'Sister', 'Other relative', 'Other']
export interface CustomerAccount {
  profile: Profile
  user: { username: string; email: string | null; emailConfirmed: boolean; twoFactorEnabled: boolean; blocked: boolean; lockedUntil: string | null } | null
}
export interface LedgerTxn { date: string; amount: number; description: string; category: string }
export interface CustomerDetail {
  id: string; name: string; profile: string; demoNote: string; balance: number; clock: string; historyDays: number; monthlyOutflow: number;
  suggestedBuffer: number; deposits: Deposit[]; recent: LedgerTxn[]; interestAccruedThisPeriod: number; savingsRate: number
}
export interface CashResult { customerId: string; date: string; amount: number; balanceAfter: number; description: string; replayed: boolean }
export interface BreakPreview {
  depositId: string; asOf: string; daysHeld: number; principal: number; contractRate: number; penaltyRate: number; effectiveRate: number
  interest: number; payout: number; interestForgone: number; terms: string; tds: number; netCredit: number; tdsBasis: string
}
export interface BreakResult { deposit: Deposit; payout: number; balanceAfter: number; tds: number }
export interface QuoteLeg { leg: number; productCode: string; productName: string; tenorMonths: number; annualRate: number; amount: number; maturityDate: string; interest: number; maturityAmount: number }
export interface Quote {
  quoteId: string; customerId: string; startDate: string; expiresAt: string; rateCardVersion: number; legs: QuoteLeg[];
  totalAmount: number; totalInterest: number; balanceAfter: number; warnings: string[]; terms: string; status: string
}
export interface Booking { quoteId: string; deposits: Deposit[]; totalDebited: number; balanceAfter: number }
export interface BookingLeg { productCode: string; amount: number }
export interface PlanInputs { maxLockMonths: number; minBuffer: number; riskTolerance: number; extraExpenses: PlannedExpense[] }

export interface Me { username: string; displayName: string; role: 'customer' | 'admin'; customerId: string | null; email?: string | null; emailConfirmed?: boolean; twoFactorEnabled?: boolean }
export interface AuditEvent { id: number; utc: string; actor: string; ip: string | null; action: string; target: string | null; success: boolean; detail: string | null }
export interface RateProduct { code: string; name: string; tenorMonths: number; annualRate: number; minAmount: number; maxAmount: number }
export interface RateCard { version: number; effectiveFrom: string; publishedBy: string; products: RateProduct[]; savingsRate: number; maxDepositsPerPlan: number; prematurePenaltyRate: number }
export interface PublishResult { card: RateCard; changedProducts: string[]; invalidatedQuotes: number }
export interface Payout { customerId: string; deposit: Deposit }
export interface EndOfDayRun { businessDate: string; trigger: string; payouts: Payout[]; accrualRows: number; interestCredits: number; interestCredited: number }
export interface JobRun { id: number; trigger: string; startedUtc: string; businessDate: string; maturitiesPaid: number; accrualRows: number; interestCredits: number; interestCredited: number }
export interface CustomerSummary {
  customerId: string; name: string; savingsBalance: number; activeFdCount: number; activeFdPrincipal: number; activeFdMaturityValue: number
  activeFdAccruedInterest: number; savingsInterestCredited: number; totalDeposits: number; lastTransactionDate: string | null
}
export interface FdValuation {
  depositId: string; customerId: string; customerName: string; productCode: string; status: string; principal: number; annualRate: number; tenorMonths: number
  startDate: string; maturityDate: string; daysHeld: number; termDays: number; computedInterest: number; computedMaturityValue: number
  storedMaturityValue: number; accruedInterestToDate: number; paidAmount: number | null
}
export interface DepositReport {
  asOf: string
  totals: { customers: number; savingsBalance: number; activeFdCount: number; activeFdPrincipal: number; activeFdMaturityValue: number; activeFdAccruedInterest: number; savingsInterestCredited: number; totalDeposits: number }
  byProduct: { productCode: string; count: number; principal: number; maturityValue: number }[]
  customers: CustomerSummary[]
}

export interface Mode { mode: 'live' | 'demo'; registration: boolean; demoAccounts: boolean; clock: string; sessionIdleMinutes: number }
export interface RegisterInput { username: string; email: string; displayName: string; password: string; dateOfBirth: string; pan: string }
export interface Profile { id: string; name: string; openedOn: string | null; dateOfBirth: string | null; panMasked: string | null; declaration15GH: boolean; financialYear: number; nominee: Nominee | null; closedOn: string | null }
export interface TdsRecord { id: number; customerId: string; financialYear: number; depositId: string; date: string; interest: number; rate: number; tds: number; basis: string }
export interface TaxSummary {
  customerId: string; financialYear: number; financialYearLabel: string; panOnFile: boolean; senior: boolean; declaration15GH: boolean
  threshold: number; rate: number; fdInterestPaid: number; tdsDeducted: number; records: TdsRecord[]
}

export class ApiError extends Error {
  status: number
  constructor(message: string, status: number) { super(message); this.status = status }
}

let onUnauthorized: () => void = () => {}
export const setUnauthorizedHandler = (f: () => void) => { onUnauthorized = f }

async function call<T>(path: string, init?: RequestInit): Promise<T> {
  const res = await fetch(path, { credentials: 'same-origin', headers: { 'content-type': 'application/json' }, ...init })
  const text = await res.text()
  let body: { error?: string } | null = null
  try { body = text ? JSON.parse(text) : null } catch { body = null }
  if (res.status === 401 && !path.startsWith('/api/auth/')) onUnauthorized()
  if (!res.ok) throw new ApiError(body?.error ?? `${res.status} ${res.statusText}`, res.status)
  return body as T
}
const post = <T,>(path: string, body: unknown = {}) => call<T>(path, { method: 'POST', body: JSON.stringify(body) })
const put = <T,>(path: string, body: unknown) => call<T>(path, { method: 'PUT', body: JSON.stringify(body) })

export const api = {
  me: () => call<Me>('/api/auth/me'),
  /** Either the signed-in user, or `twoFactorRequired` when an authenticator code must follow. */
  login: (username: string, password: string) => post<Me | { twoFactorRequired: true }>('/api/auth/login', { username, password }),
  login2fa: (code: string, recoveryCode = '') => post<Me>('/api/auth/login/2fa', recoveryCode ? { recoveryCode } : { code }),
  setup2fa: () => post<{ sharedKey: string; authenticatorUri: string }>('/api/auth/2fa/setup'),
  enable2fa: (code: string) => post<{ enabled: boolean; recoveryCodes: string[] }>('/api/auth/2fa/enable', { code }),
  disable2fa: (password: string) => post<{ enabled: boolean }>('/api/auth/2fa/disable', { password }),
  newRecoveryCodes: (password: string) => post<{ recoveryCodes: string[] }>('/api/auth/2fa/recovery-codes', { password }),
  confirmEmail: (userId: string, token: string) => post<{ ok: boolean }>('/api/auth/confirm-email', { userId, token }),
  resendConfirmation: () => post<{ message: string }>('/api/auth/resend-confirmation'),
  signOutEverywhere: () => post<{ ok: boolean }>('/api/auth/sign-out-everywhere'),
  closeAccount: (id: string, password: string) => post<Profile>(`/api/customers/${id}/close`, { confirm: true, password }),
  certificateUrl: (id: string, fy?: number) => `/api/customers/${id}/certificate${fy ? `?fy=${fy}` : ''}`,
  activity: () => call<AuditEvent[]>('/api/auth/activity'),
  audit: (actor: string) => call<AuditEvent[]>(`/api/admin/audit?take=200${actor ? `&actor=${encodeURIComponent(actor)}` : ''}`),
  /** Last 90 days by default; the server also takes ?from=&to= (yyyy-mm-dd). */
  statementCsvUrl: (id: string, from?: string, to?: string) => `/api/customers/${id}/statement.csv${from && to ? `?from=${from}&to=${to}` : ''}`,
  logout: () => post<{ ok: boolean }>('/api/auth/logout'),
  mode: () => call<Mode>('/api/mode'),
  register: (r: RegisterInput) => post<Me>('/api/auth/register', r),
  forgotPassword: (email: string) => post<{ message: string }>('/api/auth/forgot-password', { email }),
  resetPassword: (email: string, token: string, newPassword: string) => post<{ ok: boolean }>('/api/auth/reset-password', { email, token, newPassword }),
  changePassword: (currentPassword: string, newPassword: string) => post<{ ok: boolean }>('/api/auth/change-password', { currentPassword, newPassword }),
  profile: (id: string) => call<Profile>(`/api/customers/${id}/profile`),
  updateProfile: (id: string, p: { pan?: string; dateOfBirth?: string; declaration15GH?: boolean }) => put<Profile>(`/api/customers/${id}/profile`, p),
  setNominee: (id: string, n: { name: string; relation?: string; dateOfBirth?: string; guardian?: string }) => put<Profile>(`/api/customers/${id}/nominee`, n),
  setInstruction: (id: string, fdId: string, instruction: MaturityInstruction) => put<Deposit>(`/api/customers/${id}/deposits/${fdId}/instruction`, { instruction }),
  customerAccount: (id: string) => call<CustomerAccount>(`/api/admin/customers/${id}/account`),
  blockCustomer: (id: string, blocked: boolean, reason = '') => post<{ blocked: boolean }>(`/api/admin/customers/${id}/block`, { blocked, reason }),
  tax: (id: string) => call<TaxSummary>(`/api/customers/${id}/tax`),
  tds: () => call<{ financialYear: number; records: TdsRecord[] }>('/api/admin/tds'),
  clock: () => call<{ date: string }>('/api/clock'),
  offers: () => call<RateCard>('/api/offers'),
  customer: (id: string) => call<CustomerDetail>(`/api/customers/${id}`),
  plan: (id: string, inputs: PlanInputs) => post<PlanResponse>(`/api/customers/${id}/plan`, inputs),
  /** One leg → single-deposit quote; several legs → whole-plan quote. Both are confirmed all-or-nothing. */
  quote: (id: string, legs: BookingLeg[], minBuffer: number, planRateCardVersion: number | null) => legs.length === 1
    ? post<Quote>(`/api/customers/${id}/deposits/quote`, { ...legs[0], minBuffer, planRateCardVersion })
    : post<Quote>(`/api/customers/${id}/deposits/quote-plan`, { legs, minBuffer, planRateCardVersion }),
  confirm: (id: string, quoteId: string) => post<Booking>(`/api/customers/${id}/deposits/confirm`, { quoteId, confirm: true }),
  /** requestId makes a retry safe: the server applies one movement per id. */
  cash: (id: string, kind: 'deposit' | 'withdraw', amount: number, description: string, requestId: string) =>
    post<CashResult>(`/api/customers/${id}/cash/${kind}`, { amount, description, requestId }),
  breakPreview: (id: string, fdId: string) => call<BreakPreview>(`/api/customers/${id}/deposits/${fdId}/break`),
  breakDeposit: (id: string, fdId: string, expectedPayout: number) =>
    post<BreakResult>(`/api/customers/${id}/deposits/${fdId}/break`, { confirm: true, expectedPayout }),
  rates: () => call<{ current: RateCard; history: RateCard[] }>('/api/admin/rates'),
  publishRates: (changes: { productCode: string; annualRate: number }[], savingsRate: number | null) =>
    post<PublishResult>('/api/admin/rates', { changes, savingsRate }),
  advance: (days: number) => post<{ date: string; payouts: Payout[]; run: EndOfDayRun }>('/api/admin/clock/advance', { days }),
  settle: () => post<{ date: string; payouts: Payout[]; run: EndOfDayRun }>('/api/admin/settle'),
  report: () => call<DepositReport>('/api/admin/report'),
  deposits: (status: string | null) => call<FdValuation[]>(`/api/admin/deposits${status ? `?status=${status}` : ''}`),
  jobs: () => call<JobRun[]>('/api/admin/jobs'),
  runEndOfDay: () => post<EndOfDayRun>('/api/admin/jobs/end-of-day'),
  reset: () => post<{ date: string }>('/api/admin/demo/reset'),
  evaluation: () => call<EvalResults>('/api/evaluation'),
}

export interface ForecastRow { set: string; subset: string; method: string; horizon: number; n: number; mae: number; relMae: number; coverage80: number; coverage90: number; meanWidth90: number; pinball: number }
export interface DecisionRow {
  set: string; subset: string; method: string; n: number; meanLocked: number; lockedShare: number; meanGrossInterest: number; meanUpliftVsLiquid: number;
  shortfallFreq: number; shortfallCi95: number; excessShortfallVsLiquid: number; severityGivenShortfall: number; meanMaxDeficit: number; p95MaxDeficit: number;
  hardShortfallFreq: number; meanGrossWithRecourse: number; brokeFreq: number
}
export interface PairedRow { set: string; a: string; b: string; n: number; meanGrossDiff: number; meanGrossDiffCi95: number[]; aEarnsMoreShare: number; bothShortfall: number; onlyAShortfall: number; onlyBShortfall: number }
export interface RiskCalRow { set: string; subset: string; method: string; n: number; predictedShortfall: number; realizedShortfall: number; predictedLiquid: number; realizedLiquid: number }
export interface EvalResults {
  quick: boolean; elapsedSeconds: number; split: Record<string, unknown>; data: { baseCustomers: number; shiftedCustomers: number };
  priors: Record<string, number>; forecast: ForecastRow[]; decisions: DecisionRow[]; pairedVsBaseline: PairedRow[]; riskCalibration?: RiskCalRow[]
}
