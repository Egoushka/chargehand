import { Link } from '@tanstack/react-router';
import { useState } from 'react';
import { formatDateTime, formatTime } from '../../lib/format';
import { Button, EmptyState, Panel, StatusPill } from '../../ui';
import { type Finish, failureCauses, type Outcome, pullRequestLink } from './live';
import { scopeName } from './model';

const OUTCOMES: { id: Outcome; label: string }[] = [
  { id: 'done', label: 'done' },
  { id: 'failed', label: 'failed' },
  { id: 'cancelled', label: 'cancelled' },
];

/** The rows drawn at once; "Show more" adds as many again. A busy day ends hundreds of items. */
const STEP = 20;

export function Finished({ finished, total }: { finished: Finish[]; total: number }) {
  const [outcome, setOutcome] = useState<Outcome>();
  const [limit, setLimit] = useState(STEP);
  const rows = outcome ? finished.filter((f) => f.outcome === outcome) : finished;
  const causes = failureCauses(finished).filter((c) => c.count > 1);
  return (
    <Panel title="Finished today" aria-label="Finished today" count={rows.length} flush>
      {finished.length === 0 ? (
        <EmptyState
          icon="clock"
          title={total > 0 ? 'No finished item matches' : 'Nothing finished yet today'}
          text={
            total > 0
              ? 'Clear the filter to see every item.'
              : 'Finished items stay here until the day ends (UTC).'
          }
        />
      ) : (
        <>
          <fieldset className="pool-outcomes">
            <legend className="ch-sr">Result</legend>
            {OUTCOMES.map((o) => {
              const count = finished.filter((f) => f.outcome === o.id).length;
              return count > 0 ? (
                <Button
                  key={o.id}
                  label={`${count} ${o.label}`}
                  size="sm"
                  aria-pressed={outcome === o.id}
                  variant={outcome === o.id ? 'primary' : undefined}
                  onClick={() => {
                    setOutcome(outcome === o.id ? undefined : o.id);
                    setLimit(STEP);
                  }}
                />
              ) : null;
            })}
          </fieldset>
          {causes.length > 0 && outcome !== 'done' && outcome !== 'cancelled' ? (
            <ul className="list-reset pool-why-list" aria-label="Why items failed">
              {causes.map((c) => (
                <li key={c.why} className="small">
                  <span className="mono">{c.count}×</span> <span className="dim">{c.why}</span>
                </li>
              ))}
            </ul>
          ) : null}
          <ul className="list-reset">
            {rows.slice(0, limit).map((f) => (
              <Row key={f.item.key} finish={f} />
            ))}
          </ul>
          {rows.length > limit ? (
            <div className="pool-note">
              <Button
                label={`Show ${Math.min(STEP, rows.length - limit)} more of ${rows.length}`}
                size="sm"
                variant="quiet"
                onClick={() => setLimit(limit + STEP)}
              />
            </div>
          ) : null}
        </>
      )}
    </Panel>
  );
}

const PILL = { done: 'done', failed: 'failed', cancelled: 'cancelled' } as const;

function Row({ finish: { item, outcome, why } }: { finish: Finish }) {
  const pr = item.opened ? pullRequestLink(item.opened) : undefined;
  return (
    <li className="pool-row pool-entry pad">
      <div className="pool-row__main">
        <span className="pool-line__title">{item.title}</span>
        <span className="dim small">{scopeName(item)}</span>
        {why ? <span className="small pool-why">{why}</span> : null}
      </div>
      <div className="pool-result small">
        <StatusPill status={PILL[outcome]} label={outcome} bare />
        <span className="mono dim" title={item.done_at ? formatDateTime(item.done_at) : undefined}>
          {item.done_at ? formatTime(item.done_at) : '—'}
        </span>
        {pr ? (
          <a className="link" href={pr.href} target="_blank" rel="noreferrer">
            PR {pr.label}
          </a>
        ) : null}
        {item.run_id ? (
          <Link className="link" to="/runs/$runId" params={{ runId: item.run_id }}>
            Batch
          </Link>
        ) : null}
      </div>
    </li>
  );
}
