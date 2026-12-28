import type { PoolItemBody, PoolScopeBody } from '../../api/pool';

// derive: the server accepts a priority from 0 to 100 (PUT /v1/pool/items/{key}/priority), so a step moves an item a tenth of that range
export const PRIORITY_MAX = 100;
export const PRIORITY_STEP = 10;

// derive: the server accepts a ration from 0 to 100 percent of the host's cores (PUT /v1/pool/control); turning auto off starts the slider at the whole host, the room auto starts from
export const RATION_MAX = 100;

/** What a click on the up or down button sets: one step from the item's priority, kept inside the range the server accepts. */
export const stepPriority = (priority: number, direction: 1 | -1): number =>
  Math.min(PRIORITY_MAX, Math.max(0, priority + direction * PRIORITY_STEP));

export const sameScope = (a: PoolScopeBody, b: PoolScopeBody): boolean =>
  a.repository === b.repository && a.area === b.area;

export const scopeName = (scope: PoolScopeBody): string =>
  [scope.repository, scope.area].filter(Boolean).join(' · ');

export interface QueueGroup extends PoolScopeBody {
  items: PoolItemBody[];
  /** The highest priority in the scope: the pool ranks a scope by its best item. */
  priority: number;
  /** Why the scope waits, once per distinct reason; empty when nothing holds it. */
  reasons: string[];
}

/**
 * The queued items the pool itself starts, grouped by scope. Items a named session runs (`kind`) are not the pool's to start, and an
 * area the owner holds is listed under Held, so neither is here. Scopes with the highest priority come first, then the oldest.
 */
export function queueGroups(queue: PoolItemBody[], held: PoolScopeBody[]): QueueGroup[] {
  const groups = new Map<string, QueueGroup>();
  for (const item of queue) {
    if (item.state !== 'queued' || item.kind || held.some((h) => sameScope(h, item))) continue;
    const key = `${item.repository}\n${item.area}`;
    const group = groups.get(key) ?? {
      repository: item.repository,
      area: item.area,
      items: [],
      priority: 0,
      reasons: [],
    };
    group.items.push(item);
    group.priority = Math.max(group.priority, item.priority);
    if (item.reason && !group.reasons.includes(item.reason)) group.reasons.push(item.reason);
    groups.set(key, group);
  }
  const list = [...groups.values()];
  for (const group of list)
    group.items.sort(
      (a, b) => a.position - b.position || a.enqueued_at.localeCompare(b.enqueued_at),
    );
  return list.sort(
    (a, b) =>
      b.priority - a.priority ||
      (a.items[0]?.enqueued_at ?? '').localeCompare(b.items[0]?.enqueued_at ?? ''),
  );
}

/** The two settings the server logs by field name; a hold or a priority is logged as `hold <repository>/<area>` or `priority <key>` and shows as it is. */
export const FIELD_LABEL: Record<string, string> = {
  paused: 'Pause',
  ration_percent: 'Ration',
};

export const fieldLabel = (field: string): string => FIELD_LABEL[field] ?? field;

/** The server's reasons name a subscription window by its field; a reader knows it by its length. */
export const plainWindows = (text: string): string =>
  text.replaceAll('five_hour', '5-hour').replaceAll('seven_day', '7-day');
