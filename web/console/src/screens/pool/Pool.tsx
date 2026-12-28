import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback, useEffect, useId, useMemo, useState } from 'react';
import {
  type PoolControlBody,
  type PoolItemBody,
  type PoolItemsBody,
  type PoolRunNowBody,
  type PoolScopeBody,
  poolControlQuery,
  poolItemsQuery,
  poolTriageQuery,
  usePoolControl,
  usePoolItemPriority,
  usePoolScope,
} from '../../api/pool';
import { useCancelRuns } from '../../api/queries';
import { useNow } from '../../lib/useNow';
import { keysBelongElsewhere } from '../../shell/hotkeys';
import { useIsPhone } from '../../shell/useIsPhone';
import {
  Banner,
  Button,
  ConfirmDialog,
  ErrorState,
  Field,
  Input,
  InputGroup,
  Panel,
  Select,
  Switch,
} from '../../ui';
import { isForbidden, useOwnerGate } from '../admin/gate';
import { OwnerOnly } from '../admin/OwnerOnly';
import { PanelSkeleton } from '../admin/parts';
import { Finished } from './Finished';
import {
  besideThePool,
  type Filters,
  finishOf,
  isFiltered,
  matches,
  NO_FILTERS,
  type RunningWork,
  waitCauses,
} from './live';
import { queueGroups, RATION_MAX, scopeName } from './model';
import { NextStart } from './NextStart';
import { Changes, Held } from './parts';
import { Running } from './Running';
import { Waiting } from './Waiting';
import './pool.css';

/** What each worker does and whether it moves, why the rest waits, how today's items ended, and the owner's controls over all of it. */
export function Pool() {
  const gate = useOwnerGate();
  const control = useQuery({ ...poolControlQuery(), enabled: gate.allowed });
  const items = useQuery({ ...poolItemsQuery(), enabled: gate.allowed });
  if (gate.denied || isForbidden(control.error))
    return <OwnerOnly title="Pool" route="GET /v1/pool/control" account={gate.name} />;
  const data = control.data;
  const queue = items.data;
  const failed = (control.isError && !data) || (items.isError && !queue);
  return (
    <div className="screen">
      {failed ? (
        <>
          <h1 className="screen__title">Pool</h1>
          <ErrorState
            title="Cannot load the pool"
            call={control.isError && !data ? 'GET /v1/pool/control' : 'GET /v1/pool/items'}
            detail={(control.error ?? items.error)?.message}
            onRetry={() => {
              control.refetch();
              items.refetch();
            }}
          />
        </>
      ) : data === undefined || queue === undefined ? (
        <>
          <h1 className="screen__title">Pool</h1>
          <PanelSkeleton title="Running" lines={[100, 80, 90]} />
        </>
      ) : (
        <Loaded
          data={data}
          queue={queue}
          readAt={items.dataUpdatedAt}
          stale={items.isError || control.isError}
        />
      )}
    </div>
  );
}

const distinct = (values: string[]) => [...new Set(values)].sort();

/** The rows j and k move between, in the order they are drawn. */
const rowButtons = () => [...document.querySelectorAll<HTMLElement>('[data-pool-row]')];

const stopText = (row: RunningWork | undefined): string => {
  if (row?.beside) return 'The whole run ends as cancelled. Nothing from a stopped task is pushed.';
  const one = row?.items.length === 1;
  return `${one ? 'Its item ends' : `Its ${row?.items.length} items end`} as cancelled and ${one ? 'does' : 'do'} not go back in the queue. Nothing from a stopped task is pushed.`;
};

function useRowKeys(collapse: () => void) {
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (event.metaKey || event.ctrlKey || event.altKey || keysBelongElsewhere(event.target))
        return;
      if (event.key === 'Escape') return collapse();
      const by = event.key === 'j' ? 1 : event.key === 'k' ? -1 : 0;
      if (!by) return;
      const rows = rowButtons();
      const at = rows.indexOf(document.activeElement as HTMLButtonElement);
      const next = rows[at < 0 ? 0 : Math.max(0, Math.min(rows.length - 1, at + by))];
      next?.focus();
      next?.scrollIntoView?.({ block: 'nearest' });
    };
    document.addEventListener('keydown', onKey);
    return () => document.removeEventListener('keydown', onKey);
  }, [collapse]);
}

interface LoadedProps {
  data: PoolControlBody;
  queue: PoolItemsBody;
  /** When the browser got the answer: with the server's own time it gives the server's clock now. */
  readAt: number;
  /** The newest poll failed: what is shown is the last good answer. */
  stale: boolean;
}

function Loaded({ data, queue, readAt, stale }: LoadedProps) {
  const queryClient = useQueryClient();
  const phone = useIsPhone();
  const triage = useQuery(poolTriageQuery());
  const write = usePoolControl();
  const hold = usePoolScope('hold');
  const release = usePoolScope('release');
  const runNow = usePoolScope('run-now');
  const priority = usePoolItemPriority();
  const cancel = useCancelRuns();
  const [started, setStarted] = useState<string>();
  const [stopping, setStopping] = useState<RunningWork>();
  const [filters, setFilters] = useState<Filters>(NO_FILTERS);
  const [open, setOpen] = useState<ReadonlySet<string>>(new Set());
  const now = Date.parse(queue.at) + Math.max(0, useNow() - readAt);

  const set = (change: Partial<Filters>) => setFilters((f) => ({ ...f, ...change }));
  const toggle = useCallback((id: string) => {
    setOpen((current) => {
      const next = new Set(current);
      if (!next.delete(id)) next.add(id);
      return next;
    });
  }, []);
  useRowKeys(useCallback(() => setOpen(new Set()), []));

  const view = useMemo(() => {
    const workers = [...queue.workers, ...(queue.finishing ?? [])];
    const others = (queue.others ?? []).map(besideThePool);
    const held = new Map<string, PoolItemBody[]>();
    for (const item of queue.queue)
      if (item.state === 'claimed' && item.worker)
        held.set(item.worker, [...(held.get(item.worker) ?? []), item]);
    const everyGroup = queueGroups(queue.queue, data.held);
    const inScope = queueGroups(
      queue.queue.filter((i) => matches(filters, i, [i.title])),
      data.held,
    );
    return {
      total: workers.length + others.length,
      running: [
        ...workers.map((worker): RunningWork => ({ worker, items: held.get(worker.id) ?? [] })),
        ...others,
      ].filter((r) =>
        matches(filters, r.worker, [
          ...r.items.map((i) => i.title),
          r.title ?? '',
          r.beside ?? '',
          r.worker.model ?? '',
        ]),
      ),
      waiting: everyGroup.reduce((sum, g) => sum + g.items.length, 0),
      causes: waitCauses(inScope, queue.holds ?? []),
      groups: filters.reason
        ? queueGroups(
            queue.queue.filter(
              (i) => i.reason === filters.reason && matches(filters, i, [i.title]),
            ),
            data.held,
          )
        : inScope,
      finished: queue.done
        .filter((i) => matches(filters, i, [i.title, i.reason ?? '']))
        .map(finishOf),
      scopes: [...workers, ...others.map((o) => o.worker), ...queue.queue, ...queue.done].filter(
        (s) => s.repository,
      ),
    };
  }, [queue, data.held, filters]);

  const writes = [write, hold, release, runNow, priority, cancel];
  const failure = writes.find((m) => m.isError)?.error;
  const busy = writes.some((m) => m.isPending);
  const same = (scope: PoolScopeBody): PoolScopeBody => ({
    repository: scope.repository,
    area: scope.area,
  });
  const run = (scope: PoolScopeBody) => {
    setStarted(undefined);
    runNow.mutate(same(scope), {
      onSuccess: (body) => {
        const result = body as PoolRunNowBody;
        setStarted(
          result.started
            ? `Started worker ${result.worker} for ${scopeName(result)}.`
            : `${scopeName(result)} was not started: ${result.refused}`,
        );
      },
    });
  };
  const stop = () => {
    const runId = stopping?.worker.run_id;
    setStopping(undefined);
    if (!runId) return;
    cancel.mutate([runId], {
      onSuccess: ([outcome]) =>
        setStarted(
          outcome?.result === 'cancelling'
            ? 'The worker is stopping. Its items end as cancelled.'
            : 'The worker had already ended, or another process runs it.',
        ),
      onSettled: () => queryClient.invalidateQueries({ queryKey: ['pool'] }),
    });
  };

  const finishing = queue.finishing?.length ? `${queue.finishing.length} finishing · ` : '';
  return (
    <>
      <div className="screen__head">
        <div>
          <h1 className="screen__title">Pool</h1>
          <p className="screen__sub">
            {`${queue.workers.length + (queue.others?.length ?? 0)} running · ${finishing}${view.waiting} waiting · ${queue.done.length} finished today`}
            {stale ? ' · not refreshed, showing the last answer' : ''}
          </p>
        </div>
      </div>
      {failure ? (
        <Banner tone="danger" icon="alert-circle" title="The change was not made" role="alert">
          {failure.message}
        </Banner>
      ) : null}
      {started ? (
        <Banner tone="info" icon="info" title="Pool">
          {started}
        </Banner>
      ) : null}
      {data.paused ? (
        <Banner tone="warn" icon="pause" title="Paused">
          No worker starts. The ones already running finish.
        </Banner>
      ) : null}
      <div className="toolbar toolbar--filters">
        <InputGroup icon="search">
          <Input
            type="search"
            aria-label="Filter the pool"
            placeholder="Filter by title or reason"
            data-filter-input
            touch={phone}
            value={filters.text}
            onChange={(e) => set({ text: e.target.value })}
          />
          {phone ? null : <kbd className="ch-kbd">/</kbd>}
        </InputGroup>
        <Select
          aria-label="Repository"
          value={filters.repository}
          touch={phone}
          onChange={(e) => set({ repository: e.target.value, area: '' })}
        >
          <option value="">Repository: any</option>
          {distinct(view.scopes.map((s) => s.repository)).map((r) => (
            <option key={r}>{r}</option>
          ))}
        </Select>
        <Select
          aria-label="Area"
          value={filters.area}
          touch={phone}
          onChange={(e) => set({ area: e.target.value })}
        >
          <option value="">Area: any</option>
          {distinct(
            view.scopes
              .filter((s) => !filters.repository || s.repository === filters.repository)
              .map((s) => s.area)
              .filter(Boolean),
          ).map((a) => (
            <option key={a}>{a}</option>
          ))}
        </Select>
        {isFiltered(filters) ? (
          <Button
            label="Clear filter"
            variant="quiet"
            size="sm"
            onClick={() => setFilters(NO_FILTERS)}
          />
        ) : null}
        {phone ? null : (
          <span className="dim small pool-keys">
            <kbd className="ch-kbd">j</kbd> <kbd className="ch-kbd">k</kbd> move{' '}
            <kbd className="ch-kbd">Enter</kbd> open
          </span>
        )}
      </div>
      <div className="g-split pool-split">
        <div className="stack">
          <Running
            rows={view.running}
            total={view.total}
            quiet={queue.quiet}
            now={now}
            open={open}
            onToggle={toggle}
            onStop={setStopping}
          />
          <Waiting
            groups={view.groups}
            total={view.waiting}
            causes={view.causes}
            reason={filters.reason}
            now={now}
            busy={busy}
            open={open}
            onToggle={toggle}
            onReason={(reason) => set({ reason })}
            onHold={(scope) => hold.mutate(same(scope))}
            onRunNow={run}
            onPriority={(item, value) => priority.mutate({ key: item.key, priority: value })}
          />
          <Finished finished={view.finished} total={queue.done.length} />
        </div>
        <div className="stack">
          <Control
            data={data}
            busy={busy}
            onPause={(paused) => write.mutate({ paused })}
            onRation={(ration) => write.mutate({ ration_percent: ration })}
          />
          <NextStart triage={triage.data} now={now} />
          {data.held.length > 0 ? (
            <Held held={data.held} busy={busy} onRelease={(scope) => release.mutate(same(scope))} />
          ) : null}
          {data.log.length > 0 ? <Changes log={data.log} /> : null}
        </div>
      </div>
      <ConfirmDialog
        open={stopping !== undefined}
        onOpenChange={(next) => {
          if (!next) setStopping(undefined);
        }}
        title={
          stopping?.beside
            ? `Stop "${stopping.title}"?`
            : `Stop the worker on ${stopping ? scopeName(stopping.worker) : ''}?`
        }
        text={stopText(stopping)}
        keepLabel="Keep it running"
        confirmLabel={stopping?.beside ? 'Stop the run' : 'Stop the worker'}
        onConfirm={stop}
        busy={cancel.isPending}
      />
    </>
  );
}

interface ControlProps {
  data: PoolControlBody;
  busy: boolean;
  onPause: (paused: boolean) => void;
  onRation: (ration: number | null) => void;
}

function Control({ data, busy, onPause, onRation }: ControlProps) {
  return (
    <Panel
      title="Control"
      aria-label="Control"
      aside={
        <Button
          label={data.paused ? 'Resume pool' : 'Pause pool'}
          icon={data.paused ? 'play' : 'pause'}
          variant={data.paused ? 'primary' : 'quiet'}
          disabled={busy}
          onClick={() => onPause(!data.paused)}
        />
      }
    >
      <div className="pool-control">
        {/* The ration is its own component so a refreshed answer resets the slider to what the server holds. */}
        <Ration key={data.ration_percent ?? 'auto'} data={data} busy={busy} onRation={onRation} />
        <p className="dim small pool-why">{data.why}</p>
      </div>
    </Panel>
  );
}

function Ration({
  data,
  busy,
  onRation,
}: {
  data: PoolControlBody;
  busy: boolean;
  onRation: (ration: number | null) => void;
}) {
  const [draft, setDraft] = useState(data.ration_percent ?? RATION_MAX);
  const autoId = useId();
  return (
    <div className="pool-ration">
      <div className="pool-auto">
        <Switch
          id={autoId}
          aria-label="Auto ration"
          checked={data.auto}
          disabled={busy}
          onChange={(event) => onRation(event.target.checked ? null : draft)}
        />
        <label htmlFor={autoId}>Auto</label>
      </div>
      {data.auto ? null : (
        <>
          <Field label="Ration, percent of host cores" hint={`${draft}% of ${data.cores} cores`}>
            {(control) => (
              <input
                {...control}
                className="pool-range"
                type="range"
                min={0}
                max={RATION_MAX}
                step={1}
                value={draft}
                disabled={busy}
                onChange={(event) => setDraft(Number(event.target.value))}
              />
            )}
          </Field>
          <Button
            label="Set ration"
            disabled={busy || draft === data.ration_percent}
            onClick={() => onRation(draft)}
          />
        </>
      )}
    </div>
  );
}
