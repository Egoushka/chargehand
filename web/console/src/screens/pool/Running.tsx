import { Link } from '@tanstack/react-router';
import { useId } from 'react';
import { useBatchTask } from '../../api/batch-task';
import type { PoolQuietBody, PoolWorkerBody } from '../../api/pool';
import type { RunStatus } from '../../api/types';
import { formatAgo, formatClock, formatDuration, formatTokens, formatUsd } from '../../lib/format';
import { safeHttpUrl } from '../../lib/url';
import { Badge, Button, buttonClass, EmptyState, Icon, LogLine, Panel } from '../../ui';
import { eventDetail, eventKey, eventKind, eventTone } from '../batch/model';
import { byUrgency, PHASE, pace, paceRule, quietSeconds, type RunningWork } from './live';
import { scopeName } from './model';

/** How many of the newest events an open row shows; the task page has all of them. */
const EVENTS = 6;

interface RunningProps {
  rows: RunningWork[];
  total: number;
  quiet?: PoolQuietBody;
  /** When the server answered: its workers' times are told against its clock. */
  now: number;
  open: ReadonlySet<string>;
  onToggle: (id: string) => void;
  onStop: (row: RunningWork) => void;
}

export function Running({ rows, total, quiet, now, open, onToggle, onStop }: RunningProps) {
  return (
    <Panel title="Running" aria-label="Running" count={rows.length} flush>
      {rows.length === 0 ? (
        <EmptyState
          icon="layers"
          title={total > 0 ? 'No running worker matches' : 'No worker is running'}
          text={
            total > 0
              ? 'Clear the filter to see every worker.'
              : 'Waiting says what holds the next one. Run now starts an area by hand.'
          }
        />
      ) : (
        <ul className="list-reset">
          {byUrgency(rows, quiet, now).map((row) => (
            <Row
              key={row.worker.id}
              row={row}
              quiet={quiet}
              now={now}
              open={open.has(row.worker.id)}
              onToggle={onToggle}
              onStop={onStop}
            />
          ))}
        </ul>
      )}
      {rows.length > 0 ? (
        <p className="pool-note dim small">
          {quiet
            ? paceRule(quiet)
            : 'Moving or stuck: not measured yet. It needs 100 silences from past sessions.'}
        </p>
      ) : null}
    </Panel>
  );
}

function PaceBadge({
  worker,
  quiet,
  now,
}: {
  worker: PoolWorkerBody;
  quiet?: PoolQuietBody;
  now: number;
}) {
  const phase = worker.phase ? PHASE[worker.phase] : undefined;
  if (phase) return <Badge label={phase} tone="info" />;
  const state = pace(worker, quiet, now);
  if (!state) return null;
  const silent = formatDuration(quietSeconds(worker, now));
  if (state === 'moving') return <Badge label="Moving" tone="ok" />;
  return state === 'quiet' ? (
    <Badge label={`Quiet ${silent}`} tone="warn" />
  ) : (
    <Badge label={`Stuck? Silent ${silent}`} tone="danger" />
  );
}

function Row({
  row,
  quiet,
  now,
  open,
  onToggle,
  onStop,
}: {
  row: RunningWork;
  quiet?: PoolQuietBody;
  now: number;
  open: boolean;
  onToggle: (id: string) => void;
  onStop: (row: RunningWork) => void;
}) {
  const { worker: w, items } = row;
  const task = row.beside ? row.task : w.id;
  const body = useId();
  const first = row.title ?? items[0]?.title;
  const more = Math.max(items.length, w.items) - 1;
  const facts = [
    w.stage ? `Stage: ${w.stage}` : undefined,
    w.model,
    // A quiet or stuck badge already carries the silence.
    !w.last_at
      ? 'no activity seen yet'
      : pace(w, quiet, now) === 'moving' || !pace(w, quiet, now)
        ? `active ${formatAgo(w.last_at, new Date(now))}`
        : undefined,
    w.started_at ? `started ${formatAgo(w.started_at, new Date(now))}` : undefined,
  ].filter(Boolean);
  return (
    <li className="pool-entry">
      <button
        type="button"
        className="pool-head"
        data-pool-row
        aria-expanded={open}
        aria-controls={body}
        onClick={() => onToggle(w.id)}
      >
        <Icon name={open ? 'chevron-down' : 'chevron-right'} />
        <span className="pool-head__main">
          <span className="pool-head__line">
            <span className="pool-name">{first ?? scopeName(w)}</span>
            {first && more > 0 ? <span className="dim small">+{more} more</span> : null}
          </span>
          <span className="pool-head__line small">
            <PaceBadge worker={w} quiet={quiet} now={now} />
            {row.beside ? <Badge label={row.beside} tone="info" /> : null}
            <span>{scopeName(w)}</span>
          </span>
          <span className="dim small">{facts.join(' · ')}</span>
        </span>
        <span className="pool-figures">
          {w.tokens === undefined ? (
            <span className="dim small">tokens not measured yet</span>
          ) : (
            <span
              className="mono pool-figure"
              title={`${w.tokens.toLocaleString('en-US')} tokens the model processed, cache reads included`}
            >
              {formatTokens(w.tokens)} tokens
            </span>
          )}
          <span className="mono small dim">
            {[
              w.turns === undefined ? undefined : `${w.turns} turns`,
              w.usd_estimate === undefined
                ? undefined
                : `${formatUsd(w.usd_estimate, true)}${w.usd_estimate_partial ? ' so far, part unpriced' : ''}`,
            ]
              .filter(Boolean)
              .join(' · ')}
          </span>
        </span>
      </button>
      {open ? (
        <div id={body} className="pool-body">
          {items.length > 1 ? (
            <div>
              <span className="dim small">Also in this worker</span>
              <ol className="list-reset pool-lines">
                {items.slice(1).map((item) => (
                  <li key={item.key} className="pool-line__title">
                    {item.title}
                  </li>
                ))}
              </ol>
            </div>
          ) : null}
          <div className="pool-actions">
            {w.run_id ? (
              <>
                {task ? (
                  <Link
                    className={buttonClass({ size: 'sm' })}
                    to="/runs/$runId/tasks/$taskId"
                    params={{ runId: w.run_id, taskId: task }}
                  >
                    Open the task
                  </Link>
                ) : null}
                <Link
                  className={buttonClass({ size: 'sm' })}
                  to="/runs/$runId"
                  params={{ runId: w.run_id }}
                >
                  {task ? 'Open its batch' : 'Open the run'}
                </Link>
              </>
            ) : (
              <span className="dim small">The server has no run for this worker.</span>
            )}
            {safeHttpUrl(w.pr_url) ? (
              <a
                className={buttonClass({ size: 'sm' })}
                href={safeHttpUrl(w.pr_url) ?? undefined}
                target="_blank"
                rel="noreferrer"
              >
                Pull request
              </a>
            ) : null}
            {w.run_id ? (
              <Button
                label="Stop"
                size="sm"
                variant="danger-quiet"
                icon="stop"
                aria-label={row.beside ? `Stop ${first}` : `Stop the worker on ${scopeName(w)}`}
                onClick={() => onStop(row)}
              />
            ) : null}
          </div>
          <Silence worker={w} quiet={quiet} now={now} />
          <Beats worker={w} now={now} />
          {w.run_id && task ? <Recent batch={w.run_id} task={task} /> : null}
        </div>
      ) : null}
    </li>
  );
}

/** Why the badge says quiet or stuck, in the numbers it was derived from. */
function Silence({
  worker,
  quiet,
  now,
}: {
  worker: PoolWorkerBody;
  quiet?: PoolQuietBody;
  now: number;
}) {
  const state = pace(worker, quiet, now);
  if (!quiet || (state !== 'quiet' && state !== 'stuck')) return null;
  const [share, line] =
    state === 'stuck' ? ['99%', quiet.stuck_seconds] : ['90%', quiet.quiet_seconds];
  return (
    <p className="small pool-none">
      Its turns and tokens have not changed for {formatDuration(quietSeconds(worker, now))}. Of{' '}
      {quiet.samples} earlier silences that ended, {share} were over within {formatDuration(line)}.
    </p>
  );
}

/** Each change of the session's numbers as a tick from its start to now, so a gap shows as a gap. */
function Beats({ worker, now }: { worker: PoolWorkerBody; now: number }) {
  const beats = worker.beats ?? [];
  if (beats.length === 0) return null;
  const start = Date.parse(worker.started_at);
  const span = Math.max(1, now - start);
  return (
    <div className="pool-beats">
      <span className="dim small">
        Activity: {beats.length} {beats.length === 1 ? 'reading' : 'readings'}, latest{' '}
        {formatAgo(beats[beats.length - 1] ?? now, new Date(now))}
      </span>
      <div className="pool-beats__track" aria-hidden="true">
        {beats.map((at) => (
          <i
            key={at}
            style={{
              left: `${Math.min(100, Math.max(0, ((Date.parse(at) - start) / span) * 100))}%`,
            }}
          />
        ))}
      </div>
      <div className="pool-beats__ends dim small" aria-hidden="true">
        <span>{formatClock(worker.started_at)}</span>
        <span>now</span>
      </div>
    </div>
  );
}

/** A reading's numbers are in the row's head and its time is on the strip, so the list keeps what happened besides. */
const milestones = (events: RunStatus[]) => events.filter((e) => e.event !== 'session_progress');

/** The newest events of the worker's task; they reload while it runs. */
function Recent({ batch, task }: { batch: string; task: string }) {
  const detail = useBatchTask(batch, task, 50);
  if (detail.isPending) return <p className="dim small pool-none">Loading its events…</p>;
  const events = milestones(detail.data?.timeline.events ?? []);
  if (events.length === 0)
    return (
      <p className="dim small pool-none">
        {detail.isError
          ? `Its events did not load: ${detail.error.message}`
          : 'No event besides its readings yet.'}
      </p>
    );
  return (
    <section className="pool-events" aria-label="Recent events">
      {events
        .slice(-EVENTS)
        .reverse()
        .map((e) => (
          <LogLine
            key={eventKey(e)}
            time={e.at ? formatClock(e.at) : ''}
            kind={eventKind(e).replaceAll('_', ' ')}
            detail={eventDetail(e).replace(`task ${task}: `, '')}
            tone={eventTone(e)}
            wrap
          />
        ))}
    </section>
  );
}
