import { useQuery } from '@tanstack/react-query';
import { useId, useState } from 'react';
import {
  type PoolControlBody,
  type PoolRunNowBody,
  type PoolScopeBody,
  poolControlQuery,
  poolItemsQuery,
  usePoolControl,
  usePoolItemPriority,
  usePoolScope,
} from '../../api/pool';
import { Banner, Button, ErrorState, Field, Panel, Switch } from '../../ui';
import { isForbidden, useOwnerGate } from '../admin/gate';
import { OwnerOnly } from '../admin/OwnerOnly';
import { PanelSkeleton } from '../admin/parts';
import { queueGroups, RATION_MAX, scopeName } from './model';
import { Changes, Done, Held, Queue, Workers } from './parts';
import './pool.css';

/** Pause the pool, ration its workers, hold an area, start one now and see what waits and why. */
export function Pool() {
  const gate = useOwnerGate();
  const control = useQuery({ ...poolControlQuery(), enabled: gate.allowed });
  const items = useQuery({ ...poolItemsQuery(), enabled: gate.allowed });
  const write = usePoolControl();
  const hold = usePoolScope('hold');
  const release = usePoolScope('release');
  const runNow = usePoolScope('run-now');
  const priority = usePoolItemPriority();
  const [started, setStarted] = useState<string>();
  if (gate.denied || isForbidden(control.error))
    return <OwnerOnly title="Pool" route="GET /v1/pool/control" account={gate.name} />;

  const data = control.data;
  const queue = items.data;
  const failure = [write, hold, release, runNow, priority].find((m) => m.isError)?.error;
  const busy = [write, hold, release, runNow, priority].some((m) => m.isPending);
  const run = (scope: PoolScopeBody) => {
    setStarted(undefined);
    runNow.mutate(
      { repository: scope.repository, area: scope.area },
      {
        onSuccess: (body) => {
          const result = body as PoolRunNowBody;
          setStarted(
            result.started
              ? `Started worker ${result.worker} for ${scopeName(result)}.`
              : `${scopeName(result)} was not started: ${result.refused}`,
          );
        },
      },
    );
  };
  const same = (scope: PoolScopeBody): PoolScopeBody => ({
    repository: scope.repository,
    area: scope.area,
  });

  return (
    <div className="screen">
      <div className="screen__head">
        <div>
          <h1 className="screen__title">Pool</h1>
          <p className="screen__sub">
            Starts a worker for each queued item. Pause it, limit how many run, hold an area, or
            start one now.
          </p>
        </div>
      </div>
      {control.isError || items.isError ? (
        <ErrorState
          title="Cannot read the pool"
          call={control.isError ? 'GET /v1/pool/control' : 'GET /v1/pool/items'}
          detail={(control.error ?? items.error)?.message}
          onRetry={() => {
            control.refetch();
            items.refetch();
          }}
        />
      ) : data === undefined || queue === undefined ? (
        <PanelSkeleton title="Control" lines={[100, 80, 90]} />
      ) : (
        <>
          {failure ? (
            <Banner tone="danger" icon="alert-circle" title="The change was not made" role="alert">
              {failure.message}
            </Banner>
          ) : null}
          {started ? (
            <Banner tone="info" icon="play" title="Run now">
              {started}
            </Banner>
          ) : null}
          <Control
            data={data}
            busy={busy}
            onPause={(paused) => write.mutate({ paused })}
            onRation={(ration) => write.mutate({ ration_percent: ration })}
          />
          <Workers workers={queue.workers} now={new Date(queue.at)} />
          <Queue
            groups={queueGroups(queue.queue, data.held)}
            busy={busy}
            onHold={(scope) => hold.mutate(same(scope))}
            onRunNow={run}
            onPriority={(item, value) => priority.mutate({ key: item.key, priority: value })}
          />
          <Held held={data.held} busy={busy} onRelease={(scope) => release.mutate(same(scope))} />
          <Done done={queue.done} />
          <Changes log={data.log} />
        </>
      )}
    </div>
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
        {data.paused ? (
          <Banner tone="warn" icon="pause" title="Paused">
            No worker starts. The ones already running finish.
          </Banner>
        ) : null}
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
      <Field
        label="Ration, percent of host cores"
        hint={
          data.auto
            ? 'Auto: the capacity check sets how many workers run.'
            : `${draft}% of ${data.cores} cores${
                data.allowed_workers === undefined ? '' : ` allows ${data.allowed_workers}`
              }.`
        }
      >
        {(control) => (
          <input
            {...control}
            className="pool-range"
            type="range"
            min={0}
            max={RATION_MAX}
            step={1}
            value={draft}
            disabled={data.auto || busy}
            onChange={(event) => setDraft(Number(event.target.value))}
          />
        )}
      </Field>
      <Button
        label="Set ration"
        disabled={data.auto || busy || draft === data.ration_percent}
        onClick={() => onRation(draft)}
      />
    </div>
  );
}
