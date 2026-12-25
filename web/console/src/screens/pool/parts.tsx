import type { PoolChangeBody, PoolItemBody, PoolScopeBody, PoolWorkerBody } from '../../api/pool';
import { formatAgo, formatDateTime, formatTime, formatTokens } from '../../lib/format';
import { Button, EmptyState, IconButton, Panel } from '../../ui';
import { fieldLabel, PRIORITY_MAX, type QueueGroup, scopeName, stepPriority } from './model';

/** Why a queued item waits, in the owner's words; the server names the check that holds it. */
const REASON: Record<string, string> = {
  paused: 'the pool is paused',
  ration: 'the ration is used up',
  window: 'the subscription window is low',
};

const reasonText = (reason: string): string => REASON[reason] ?? reason;

export function Workers({ workers, now }: { workers: PoolWorkerBody[]; now: Date }) {
  return (
    <Panel title="Now" aria-label="Now" count={workers.length} flush>
      {workers.length === 0 ? (
        <EmptyState
          icon="layers"
          title="No worker is running"
          text="A worker starts when an item is queued and the pool is free to start one."
        />
      ) : (
        <ul className="list-reset">
          {workers.map((w) => (
            <li key={w.id} className="pool-row pad">
              <div className="pool-row__main">
                <span className="pool-name">{scopeName(w)}</span>
                <span className="dim small">
                  {w.items} {w.items === 1 ? 'item' : 'items'} · started{' '}
                  <span title={formatDateTime(w.started_at)}>{formatAgo(w.started_at, now)}</span>
                </span>
              </div>
              {w.tokens === undefined ? (
                <span className="dim small">tokens not measured yet</span>
              ) : (
                <span className="mono small">{formatTokens(w.tokens)} tokens</span>
              )}
            </li>
          ))}
        </ul>
      )}
    </Panel>
  );
}

interface QueueProps {
  groups: QueueGroup[];
  busy: boolean;
  onHold: (scope: PoolScopeBody) => void;
  onRunNow: (scope: PoolScopeBody) => void;
  onPriority: (item: PoolItemBody, priority: number) => void;
}

export function Queue({ groups, busy, onHold, onRunNow, onPriority }: QueueProps) {
  const total = groups.reduce((sum, g) => sum + g.items.length, 0);
  return (
    <Panel title="Waiting" aria-label="Waiting" count={total} flush>
      {groups.length === 0 ? (
        <EmptyState
          icon="check"
          title="Nothing is waiting"
          text="Queued items appear here, grouped by repository and area."
        />
      ) : (
        <ul className="list-reset">
          {groups.map((g) => (
            <li key={`${g.repository}\n${g.area}`} className="pool-scope pad">
              <div className="pool-row">
                <div className="pool-row__main">
                  <span className="pool-name">{scopeName(g)}</span>
                  <span className="dim small">
                    priority {g.priority}
                    {g.reasons.length > 0
                      ? ` · waits: ${g.reasons.map(reasonText).join(', ')}`
                      : ''}
                  </span>
                </div>
                <div className="pool-actions">
                  <Button
                    label="Hold"
                    size="sm"
                    variant="quiet"
                    icon="pause"
                    aria-label={`Hold ${scopeName(g)}`}
                    disabled={busy}
                    onClick={() => onHold(g)}
                  />
                  <Button
                    label="Run now"
                    size="sm"
                    icon="play"
                    aria-label={`Run now: ${scopeName(g)}`}
                    disabled={busy}
                    onClick={() => onRunNow(g)}
                  />
                </div>
              </div>
              <ol className="list-reset pool-items">
                {g.items.map((item) => (
                  <li key={item.key} className="pool-item">
                    <span className="pool-item__title">{item.title}</span>
                    <span className="mono small dim">{item.priority}</span>
                    <IconButton
                      icon="chevron-up"
                      size="sm"
                      label={`Raise priority of ${item.title}`}
                      disabled={busy || item.priority >= PRIORITY_MAX}
                      onClick={() => onPriority(item, stepPriority(item.priority, 1))}
                    />
                    <IconButton
                      icon="chevron-down"
                      size="sm"
                      label={`Lower priority of ${item.title}`}
                      disabled={busy || item.priority <= 0}
                      onClick={() => onPriority(item, stepPriority(item.priority, -1))}
                    />
                  </li>
                ))}
              </ol>
            </li>
          ))}
        </ul>
      )}
    </Panel>
  );
}

interface HeldProps {
  held: PoolScopeBody[];
  busy: boolean;
  onRelease: (scope: PoolScopeBody) => void;
}

export function Held({ held, busy, onRelease }: HeldProps) {
  return (
    <Panel title="Held" aria-label="Held" count={held.length} flush>
      {held.length === 0 ? (
        <p className="pad dim small pool-none">
          No area is held. Hold an area under Waiting and its items stay queued until you release
          it.
        </p>
      ) : (
        <ul className="list-reset">
          {held.map((scope) => (
            <li key={`${scope.repository}\n${scope.area}`} className="pool-row pad">
              <span className="pool-name">{scopeName(scope)}</span>
              <Button
                label="Release"
                size="sm"
                variant="quiet"
                icon="refresh"
                aria-label={`Release ${scopeName(scope)}`}
                disabled={busy}
                onClick={() => onRelease(scope)}
              />
            </li>
          ))}
        </ul>
      )}
    </Panel>
  );
}

export function Done({ done }: { done: PoolItemBody[] }) {
  return (
    <Panel title="Done today" aria-label="Done today" count={done.length} flush>
      {done.length === 0 ? (
        <EmptyState
          icon="clock"
          title="Nothing finished yet today"
          text="Finished items stay here until the day ends (UTC)."
        />
      ) : (
        <ul className="list-reset">
          {done.map((item) => (
            <li key={item.key} className="pool-row pad">
              <div className="pool-row__main">
                <span className="pool-item__title">{item.title}</span>
                <span className="dim small">{scopeName(item)}</span>
              </div>
              <span className="mono small dim">
                {item.done_at ? formatTime(item.done_at) : '—'}
              </span>
            </li>
          ))}
        </ul>
      )}
    </Panel>
  );
}

export function Changes({ log }: { log: PoolChangeBody[] }) {
  return (
    <Panel title="Changes" aria-label="Changes" count={log.length} flush>
      {log.length === 0 ? (
        <p className="pad dim small pool-none">
          No change yet. Every pause, ration, hold and priority change is listed here with who made
          it.
        </p>
      ) : (
        <ul className="list-reset">
          {log.map((c) => (
            <li key={`${c.at}\n${c.field}\n${c.new}`} className="pool-row pad">
              <div className="pool-row__main">
                <span className="pool-name">{fieldLabel(c.field)}</span>
                <span className="dim small">
                  {c.old} → {c.new}
                </span>
              </div>
              <span className="dim small" title={formatDateTime(c.at)}>
                {c.who} · {formatTime(c.at)}
              </span>
            </li>
          ))}
        </ul>
      )}
    </Panel>
  );
}
