import { useId } from 'react';
import type { PoolItemBody, PoolScopeBody } from '../../api/pool';
import { formatAgo, formatDateTime } from '../../lib/format';
import { Button, EmptyState, Icon, IconButton, Panel } from '../../ui';
import { reasonText, type WaitCause } from './live';
import { PRIORITY_MAX, plainWindows, type QueueGroup, scopeName, stepPriority } from './model';

interface WaitingProps {
  groups: QueueGroup[];
  /** Items waiting before any filter. */
  total: number;
  causes: WaitCause[];
  reason: string;
  now: number;
  busy: boolean;
  open: ReadonlySet<string>;
  onToggle: (id: string) => void;
  onReason: (reason: string) => void;
  onHold: (scope: PoolScopeBody) => void;
  onRunNow: (scope: PoolScopeBody) => void;
  onPriority: (item: PoolItemBody, priority: number) => void;
}

export const scopeKey = (scope: PoolScopeBody) => `${scope.repository}\n${scope.area}`;

export function Waiting({ groups, total, causes, reason, onReason, ...rest }: WaitingProps) {
  const shown = groups.reduce((sum, g) => sum + g.items.length, 0);
  return (
    <Panel title="Waiting" aria-label="Waiting" count={shown} flush>
      {causes.some((c) => c.reason) ? (
        <ul className="list-reset pool-causes" aria-label="Why they wait">
          {causes
            .filter((c) => c.reason)
            .map((c) => (
              <li key={c.reason} className="pool-cause">
                <Button
                  label={`${c.count} · ${reasonText(c.reason)}`}
                  size="sm"
                  aria-pressed={reason === c.reason}
                  variant={reason === c.reason ? 'primary' : undefined}
                  onClick={() => onReason(reason === c.reason ? '' : c.reason)}
                />
                {c.details.slice(0, 1).map((d) => (
                  <span key={d} className="dim small pool-cause__why">
                    {plainWindows(d)}
                    {c.details.length > 1 ? ` (and ${c.details.length - 1} other causes)` : ''}
                  </span>
                ))}
              </li>
            ))}
        </ul>
      ) : null}
      {groups.length === 0 ? (
        <EmptyState
          icon="check"
          title={total > 0 ? 'No waiting item matches' : 'Nothing is waiting'}
          text={
            total > 0
              ? 'Clear the filter to see every item.'
              : 'Queued items appear here, grouped by repository and area.'
          }
        />
      ) : (
        <ul className="list-reset">
          {groups.map((g) => (
            <Scope key={scopeKey(g)} group={g} oneCause={causes.length < 2} {...rest} />
          ))}
        </ul>
      )}
    </Panel>
  );
}

type ScopeProps = Pick<
  WaitingProps,
  'now' | 'busy' | 'open' | 'onToggle' | 'onHold' | 'onRunNow' | 'onPriority'
> & {
  group: QueueGroup;
  /** Everything waits for the same cause, which the panel already says once. */
  oneCause: boolean;
};

function Scope({
  group: g,
  oneCause,
  now,
  busy,
  open,
  onToggle,
  onHold,
  onRunNow,
  onPriority,
}: ScopeProps) {
  const body = useId();
  const id = scopeKey(g);
  const isOpen = open.has(id);
  const oldest = g.items.map((i) => i.enqueued_at).sort()[0] ?? '';
  return (
    <li className="pool-entry">
      <div className="pool-scope__top">
        <button
          type="button"
          className="pool-head"
          data-pool-row
          aria-expanded={isOpen}
          aria-controls={body}
          onClick={() => onToggle(id)}
        >
          <Icon name={isOpen ? 'chevron-down' : 'chevron-right'} />
          <span className="pool-head__main">
            <span className="pool-name">{scopeName(g)}</span>
            <span className="small pool-next">Next: {g.items[0]?.title}</span>
            <span className="dim small" title={oldest ? formatDateTime(oldest) : undefined}>
              {[
                `${g.items.length} ${g.items.length === 1 ? 'item' : 'items'}`,
                `priority ${g.priority}`,
                oldest ? `oldest ${formatAgo(oldest, new Date(now))}` : undefined,
                g.reasons.length === 0
                  ? 'not held by any check'
                  : oneCause
                    ? undefined
                    : `waits: ${g.reasons.map(reasonText).join(', ')}`,
              ]
                .filter(Boolean)
                .join(' · ')}
            </span>
          </span>
        </button>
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
      {isOpen ? (
        <ol id={body} className="list-reset pool-body pool-lines">
          {g.items.map((item) => (
            <li key={item.key} className="pool-line">
              <span className="pool-line__title">{item.title}</span>
              <span className="dim small" title={formatDateTime(item.enqueued_at)}>
                {formatAgo(item.enqueued_at, new Date(now))}
              </span>
              <span className="mono small" title="Priority, 0 to 100">
                {item.priority}
              </span>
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
      ) : null}
    </li>
  );
}
