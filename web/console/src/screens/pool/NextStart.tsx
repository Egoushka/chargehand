import type { PoolTriageBody } from '../../api/pool';
import { formatDateTime, formatDuration, formatPercent } from '../../lib/format';
import { Panel } from '../../ui';
import { plainWindows } from './model';

/** What the pool starts next and how much of the subscription window is left for it; the server's own reading, left out when it has none. */
export function NextStart({ triage, now }: { triage?: PoolTriageBody; now: number }) {
  const next = triage?.idle?.next;
  const window = triage?.window;
  if (!next && window?.left === undefined) return null;
  return (
    <Panel title="Next start" aria-label="Next start">
      <div className="pool-control">
        <dl className="pool-facts">
          {next ? (
            <>
              <dt>First in line</dt>
              <dd>{next.key.replace(/\/([^/]+)$/, ' · $1')}</dd>
            </>
          ) : null}
          {window?.left !== undefined ? (
            <>
              <dt>Subscription left</dt>
              <dd>{formatPercent(window.left * 100)}</dd>
            </>
          ) : null}
          {window?.resets_at ? (
            <>
              <dt>Resets in</dt>
              <dd title={formatDateTime(window.resets_at)}>
                {formatDuration((Date.parse(window.resets_at) - now) / 1000)}
              </dd>
            </>
          ) : null}
          {window?.allowed_workers !== undefined ? (
            <>
              <dt>Workers it allows</dt>
              <dd>{window.allowed_workers}</dd>
            </>
          ) : null}
        </dl>
        {window?.why ? <p className="dim small pool-why">{plainWindows(window.why)}</p> : null}
      </div>
    </Panel>
  );
}
