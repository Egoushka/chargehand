import type {
  PoolHoldBody,
  PoolItemBody,
  PoolOtherBody,
  PoolQuietBody,
  PoolScopeBody,
  PoolWorkerBody,
} from '../../api/pool';
import { formatDuration } from '../../lib/format';
import { type QueueGroup, sameScope, scopeName } from './model';

export interface Filters {
  text: string;
  repository: string;
  area: string;
  /** The check that holds an item; only the waiting list has one. */
  reason: string;
}

export const NO_FILTERS: Filters = { text: '', repository: '', area: '', reason: '' };

export const isFiltered = (f: Filters): boolean => Object.values(f).some((v) => v !== '');

/** Whether a row belongs to the chosen repository and area and carries the typed words in one of its texts. */
export function matches(f: Filters, scope: PoolScopeBody, texts: string[]): boolean {
  if (f.repository && scope.repository !== f.repository) return false;
  if (f.area && scope.area !== f.area) return false;
  const words = f.text.trim().toLowerCase().split(/\s+/).filter(Boolean);
  const whole = [scopeName(scope), ...texts].join(' ').toLowerCase();
  return words.every((w) => whole.includes(w));
}

/** A row of Running: a pool worker, or a run beside the pool. */
export interface RunningWork {
  worker: PoolWorkerBody;
  items: PoolItemBody[];
  /** What it works on, when no pool item says it. */
  title?: string;
  /** Why it is not a pool worker. */
  beside?: string;
  /** Its task in its run, for the task page and its events; a single run has none. */
  task?: string;
}

export function besideThePool(run: PoolOtherBody): RunningWork {
  const { kind, title, task_id, retry_of, parent_run_id, repository, started_at, ...readings } =
    run;
  return {
    worker: { ...readings, repository: repository ?? '', area: '', started_at: started_at ?? '' },
    items: [],
    task: task_id,
    title: title ?? (parent_run_id ? `Single run under ${parent_run_id}` : `Run ${run.id}`),
    beside: retry_of ? 'Retried batch' : kind === 'batch' ? 'Batch' : 'Single run',
  };
}

const URGENCY = { stuck: 0, quiet: 1, moving: 2 } as const;

/** Stuck work first, then quiet, then the rest in the server's order: the row that needs a decision is never below the fold. */
export const byUrgency = (
  rows: RunningWork[],
  quiet: PoolQuietBody | undefined,
  now: number,
): RunningWork[] => {
  const rank = (r: RunningWork) => URGENCY[pace(r.worker, quiet, now) ?? 'moving'];
  return [...rows].sort((a, b) => rank(a) - rank(b));
};

export type Pace = 'moving' | 'quiet' | 'stuck';

/** Parts of a task's life after the session: chargehand itself works then, so the session's silence says nothing. */
export const PHASE: Record<string, string> = {
  pushed: 'Branch pushed',
  verify_started: 'Checking the branch',
  verify_finished: 'Branch checked',
  pr_opened: 'Pull request open',
  integrated: 'Landing',
  task_finished: 'Finishing',
};

export const quietSeconds = (worker: PoolWorkerBody, now: number): number | undefined =>
  worker.last_at ? Math.max(0, (now - Date.parse(worker.last_at)) / 1000) : undefined;

/**
 * Whether a session moves, from how long the past sessions of this server stayed silent and still went on: past nine in ten of
 * those silences it is quiet, past 99 in 100 it is stuck. Undefined when there is nothing to judge by.
 */
export function pace(
  worker: PoolWorkerBody,
  quiet: PoolQuietBody | undefined,
  now: number,
): Pace | undefined {
  const silent = quietSeconds(worker, now);
  if (!quiet || silent === undefined || (worker.phase && PHASE[worker.phase])) return undefined;
  if (silent > quiet.stuck_seconds) return 'stuck';
  return silent > quiet.quiet_seconds ? 'quiet' : 'moving';
}

export const paceRule = (quiet: PoolQuietBody): string =>
  `Measured on ${quiet.samples.toLocaleString('en-US')} silences that sessions here came back from: ` +
  `9 in 10 ended within ${formatDuration(quiet.quiet_seconds)}, 99 in 100 within ${formatDuration(quiet.stuck_seconds)}.`;

/** Why a queued item waits, in the owner's words; the server names the check that holds it. */
const REASON: Record<string, string> = {
  paused: 'the pool is paused',
  ration: 'the ration is used up',
  window: 'the subscription window is low',
  capacity: 'the host has no room',
  decisions: 'too many decisions wait for you',
  peak: 'peak hours, when the pool starts less',
  breaker: 'its last runs kept failing',
  problem: 'the server reports a problem',
  starter: 'the last start was refused',
  lost: 'its worker was lost in a restart',
};

export const reasonText = (reason: string): string => REASON[reason] ?? reason;

export interface WaitCause {
  reason: string;
  count: number;
  /** The check's own words from its last try, one line per distinct cause. */
  details: string[];
}

/** What holds the waiting items, the biggest cause first; an item no check has held yet is under an empty reason. */
export function waitCauses(groups: QueueGroup[], holds: PoolHoldBody[]): WaitCause[] {
  const causes = new Map<string, WaitCause>();
  for (const group of groups) {
    for (const item of group.items) {
      const reason = item.reason ?? '';
      const cause = causes.get(reason) ?? { reason, count: 0, details: [] };
      cause.count += 1;
      const hold = holds.find((h) => h.check === reason && (h.every || sameScope(h, item)));
      if (hold && !cause.details.includes(hold.detail)) cause.details.push(hold.detail);
      causes.set(reason, cause);
    }
  }
  return [...causes.values()].sort((a, b) => b.count - a.count);
}

export type Outcome = 'done' | 'failed' | 'cancelled';

export interface Finish {
  item: PoolItemBody;
  outcome: Outcome;
  /** Why it did not complete, without the words every such line starts with. */
  why?: string;
}

const LEAD = /^failed: (?:\d+ of \d+ tasks? did not produce a pull request: )?/;

/** How an item ended: the pool marks an item whose run failed as done with a reason that starts with "failed:". */
export function finishOf(item: PoolItemBody): Finish {
  const why = item.reason?.replace(LEAD, '');
  if (item.state === 'cancelled' || (item.reason?.startsWith('failed:') && why === 'cancelled'))
    return { item, outcome: 'cancelled', why: why === 'cancelled' ? 'its run was stopped' : why };
  return { item, outcome: item.reason?.startsWith('failed:') ? 'failed' : 'done', why };
}

export interface FailureCause {
  why: string;
  count: number;
}

/** The failures by cause, the biggest first: many items often fail for one reason. */
export function failureCauses(finished: Finish[]): FailureCause[] {
  const causes = new Map<string, number>();
  for (const f of finished)
    if (f.outcome === 'failed' && f.why) causes.set(f.why, (causes.get(f.why) ?? 0) + 1);
  return [...causes].map(([why, count]) => ({ why, count })).sort((a, b) => b.count - a.count);
}

/** `owner/name#12` as the page it names. */
export function pullRequestLink(ref: string): { href: string; label: string } | undefined {
  const at = /^([\w.-]+\/[\w.-]+)#(\d+)$/.exec(ref);
  return at ? { href: `https://github.com/${at[1]}/pull/${at[2]}`, label: `#${at[2]}` } : undefined;
}
