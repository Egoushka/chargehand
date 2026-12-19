import { ApiError } from '../../api/client';
import type { PoolControlChange, PoolItemRow, PoolWorkerRow } from '../../api/pool';

/** The server answers the pool's routes `404` while `http.pool` is off (`ConsolePoolRead.cs`). */
export const isPoolOff = (error: unknown): boolean =>
  error instanceof ApiError && error.status === 404;

/** Any other failure: the call reached the server and it refused, or it never reached it at all. */
export const isUnreachable = (error: unknown): boolean => error != null && !isPoolOff(error);

export interface ScopeGroup {
  repository: string;
  area: string;
  count: number;
  /** The reason the next item of the scope has not started (a check name, or `starter`, `lost`, `ceiling`). */
  reason: string | null;
  priority: number;
  oldestEnqueuedAt: string;
}

/** Every queued scope, oldest-priority-first: the order the pool would start them in, closest approximation from what `GET /v1/pool/items` carries. */
export function scopeGroups(queue: PoolItemRow[]): ScopeGroup[] {
  const groups = new Map<string, ScopeGroup>();
  for (const item of queue) {
    if (item.state !== 'queued') continue;
    const key = `${item.repository}\u0000${item.area}`;
    const existing = groups.get(key);
    if (!existing) {
      groups.set(key, {
        repository: item.repository,
        area: item.area,
        count: 1,
        reason: item.position === 1 ? item.reason : null,
        priority: item.priority,
        oldestEnqueuedAt: item.enqueued_at,
      });
      continue;
    }
    existing.count += 1;
    existing.priority = Math.max(existing.priority, item.priority);
    if (item.position === 1) existing.reason = item.reason;
    if (item.enqueued_at < existing.oldestEnqueuedAt) existing.oldestEnqueuedAt = item.enqueued_at;
  }
  return [...groups.values()].sort(
    (a, b) => b.priority - a.priority || a.oldestEnqueuedAt.localeCompare(b.oldestEnqueuedAt),
  );
}

/** Live workers, the longest-running first. */
export function liveWorkers(workers: PoolWorkerRow[]): PoolWorkerRow[] {
  return [...workers].sort((a, b) => a.started_at.localeCompare(b.started_at));
}

/** `done` rows no older than `sinceMs` (default 24 h), newest first. */
export function recentDone(done: PoolItemRow[], now: number, sinceMs = 24 * 3_600_000): PoolItemRow[] {
  const since = now - sinceMs;
  return done
    .filter((row) => row.done_at != null && new Date(row.done_at).getTime() >= since)
    .sort((a, b) => (b.done_at ?? '').localeCompare(a.done_at ?? ''));
}

/** The control strip's ration line: the owner's setting beside the cores it derives, never a literal limit. */
export function rationLabel(ration_percent: number | null, auto: boolean): string {
  if (auto || ration_percent == null) return 'Auto';
  return `${ration_percent}%`;
}

export function changeLine(change: PoolControlChange): string {
  const scope = change.repository ? ` ${change.repository}/${change.area}` : '';
  const from = change.old_value == null ? '' : ` from ${String(change.old_value)}`;
  const to = change.new_value == null ? '' : ` to ${String(change.new_value)}`;
  return `${change.by} ${change.action}${scope}${from}${to}`;
}
