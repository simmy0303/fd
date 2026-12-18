import type { PlanInputs, PlanResult } from './api'
import { date, money, pct, signedMoney } from './format'

export interface Change { inputs: string[]; outcome: string; driver: string; detail: string[] }

/** Explains a recompute using only values returned by the planner (no client-side modelling). */
export function explainChange(prevIn: PlanInputs, prev: PlanResult, curIn: PlanInputs, cur: PlanResult): Change {
  const inputs: string[] = []
  if (prevIn.minBuffer !== curIn.minBuffer) inputs.push(`Minimum cash buffer ${money(prev.minBuffer)} → ${money(cur.minBuffer)}`)
  if (prevIn.maxLockMonths !== curIn.maxLockMonths) inputs.push(`Maximum lock-up ${prevIn.maxLockMonths} → ${curIn.maxLockMonths} months`)
  if (prevIn.riskTolerance !== curIn.riskTolerance) inputs.push(`Risk limit ${pct(prevIn.riskTolerance)} → ${pct(curIn.riskTolerance)}`)
  const key = (e: { date: string; amount: number; label: string }) => `${e.date}|${e.amount}|${e.label}`
  const before = new Set(prevIn.extraExpenses.map(key)), after = new Set(curIn.extraExpenses.map(key))
  curIn.extraExpenses.filter(e => !before.has(key(e))).forEach(e => inputs.push(`Added ${e.label}: ${money(e.amount)} on ${date(e.date)}`))
  prevIn.extraExpenses.filter(e => !after.has(key(e))).forEach(e => inputs.push(`Removed ${e.label}: ${money(e.amount)} on ${date(e.date)}`))

  const a = prev.preferred, b = cur.preferred
  const dLocked = b.lockedAmount - a.lockedAmount
  const dInterest = b.expectedGrossInterest - a.expectedGrossInterest
  const shape = (o: typeof a) => o.deposits.length === 0 ? 'everything liquid' : o.deposits.map(d => `${money(d.amount)} ${d.productCode}`).join(' + ')
  let outcome: string
  if (Math.abs(dLocked) < 1 && shape(a) === shape(b)) outcome = `The recommendation is unchanged: ${shape(b)}.`
  else {
    const amount = Math.abs(dLocked) < 1 ? 'locks the same total in a different shape' : `now locks ${money(Math.abs(dLocked))} ${dLocked < 0 ? 'less' : 'more'}`
    outcome = `The recommendation ${amount} (${money(a.lockedAmount)} → ${money(b.lockedAmount)}): ${shape(a)} → ${shape(b)}. ` +
      `Expected interest ${signedMoney(dInterest)}; chance of dipping below the buffer ${pct(a.shortfallProbability)} → ${pct(b.shortfallProbability)}.`
  }

  const detail: string[] = []
  const v = cur.binding.values
  if (cur.binding.code === 'risk-limit' && v.nextShortfallProbability !== undefined)
    detail.push(`Risk check on the next option: ${money(v.nextLocked)} locked would give ${pct(v.nextShortfallProbability)} against a ${pct(v.allowedShortfallProbability)} limit.`)
  if (v.dipShareIncomeInterruption !== undefined)
    detail.push(`Simulated dips come from: income interruption ${pct(v.dipShareIncomeInterruption, 0)}, large unexpected expense ${pct(v.dipShareLargeExpense, 0)}, ordinary swings ${pct(v.dipShareOrdinary, 0)}.`)
  for (const d of cur.drivers.filter(d => d.code === 'declared-expense')) detail.push(d.detail)
  if (prev.binding.code !== cur.binding.code) detail.push(`The deciding constraint changed from “${prev.binding.title}” to “${cur.binding.title}”.`)
  return { inputs, outcome, driver: `${cur.binding.title}. ${cur.binding.detail}`, detail }
}
