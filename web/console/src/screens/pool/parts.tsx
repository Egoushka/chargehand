import type { PoolChangeBody, PoolScopeBody } from '../../api/pool';
import { formatDateTime, formatTime } from '../../lib/format';
import { Button, Panel } from '../../ui';
import { fieldLabel, scopeName } from './model';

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
