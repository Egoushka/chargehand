// Server answers for the Pool screen, with invented repositories. `poolServer` keeps the owner's control state the way the server does.
import type {
  PoolControlBody,
  PoolControlChange,
  PoolItemBody,
  PoolItemsBody,
  PoolScopeBody,
  PoolTriageBody,
  PoolWorkerBody,
} from '../api/pool';
import type { RunStatus } from '../api/types';
import { taskDetail } from './fixtures-runs';

const iso = (now: number, minutesAgo: number) => new Date(now - minutesAgo * 60_000).toISOString();

export const poolItem = (over: Partial<PoolItemBody> = {}, now = Date.now()): PoolItemBody => ({
  key: 'item-1',
  repository: 'example/app',
  area: 'docs',
  title: 'Fix the typo in the readme',
  priority: 50,
  state: 'queued',
  position: 1,
  enqueued_at: iso(now, 30),
  ...over,
});

export function poolItems(over: Partial<PoolItemsBody> = {}, now = Date.now()): PoolItemsBody {
  return {
    at: new Date(now).toISOString(),
    queue: [
      poolItem({ key: 'item-1' }, now),
      poolItem({ key: 'item-2', title: 'Second doc fix', position: 2, priority: 40 }, now),
      poolItem(
        {
          key: 'item-3',
          repository: 'example/infra',
          area: 'ci',
          title: 'Pin the runner image',
          reason: 'ration',
        },
        now,
      ),
      poolItem(
        {
          key: 'item-4',
          area: 'api',
          title: 'Answer 404 for a missing user',
          state: 'claimed',
          position: 0,
          worker: 'worker-1',
          claimed_at: iso(now, 12),
        },
        now,
      ),
    ],
    done: [
      poolItem(
        {
          key: 'item-0',
          title: 'Bump a dependency',
          state: 'done',
          position: 0,
          done_at: iso(now, 60),
        },
        now,
      ),
    ],
    workers: [
      {
        id: 'worker-1',
        run_id: 'run-20260101-090000-aaaaaa',
        repository: 'example/app',
        area: 'api',
        tokens: 18_400,
        turns: 14,
        stage: 'write',
        phase: 'container_started',
        model: 'provider/model',
        last_at: iso(now, 0.3),
        beats: [11, 9.5, 8, 7.2, 4, 3.1, 2, 0.3].map((m) => iso(now, m)),
        started_at: iso(now, 12),
        items: 1,
      },
    ],
    finishing: [],
    holds: [],
    quiet: { quiet_seconds: 188, stuck_seconds: 612, samples: 854 },
    ...over,
  };
}

const READY = [
  ['api', 'Answer 404 for a missing user'],
  ['docs', 'Say which port the server opens'],
  ['ci', 'Cache the package restore'],
  ['web', 'Keep the filter when the page reloads'],
] as const;

/** A busy evening at real scale: workers that move, go quiet, look stuck and are not measured, 160 items waiting for two causes, and a day of mixed ends. */
export function busyPool(now = Date.now()): PoolItemsBody {
  const worker = (
    id: string,
    repository: string,
    area: string,
    minutes: number,
    over: Partial<PoolWorkerBody>,
  ): PoolWorkerBody => ({
    id,
    repository,
    area,
    started_at: iso(now, minutes),
    items: 1,
    ...over,
  });
  const live = (minutes: number, silent: number) => ({
    phase: 'container_started',
    model: 'provider/model',
    last_at: iso(now, silent),
    beats: Array.from(
      { length: Math.floor(minutes / 1.4) },
      (_, i) => minutes - 1 - i * 1.3 - 1.1 * Math.sin(i * 2.4),
    )
      .filter((m) => m > silent)
      .map((m) => iso(now, m))
      .concat(iso(now, silent)),
  });
  const workers = [
    worker('w-1', 'example/app', 'api', 26, {
      ...live(26, 0.4),
      run_id: 'run-20260101-090000-aaaaaa',
      tokens: 2_457_633,
      usd_estimate: 1.84,
      turns: 48,
      stage: 'write',
      items: 3,
    }),
    worker('w-2', 'example/infra', 'ci', 18, {
      ...live(18, 4.2),
      run_id: 'run-20260101-090100-bbbbbb',
      tokens: 911_204,
      turns: 21,
      stage: 'test',
    }),
    worker('w-3', 'example/site', 'web', 41, {
      ...live(41, 12.5),
      run_id: 'run-20260101-090200-cccccc',
      tokens: 3_120_880,
      turns: 63,
      stage: 'research',
      items: 2,
    }),
    worker('w-4', 'example/tools', 'docs', 1, { run_id: 'run-20260101-090300-dddddd' }),
  ];
  const finishing = [
    worker('w-5', 'example/app', 'docs', 52, {
      run_id: 'run-20260101-090400-eeeeee',
      phase: 'verify_started',
      model: 'provider/model',
      last_at: iso(now, 3),
      tokens: 4_002_310,
      turns: 77,
      stage: 'review',
    }),
  ];
  const claimed = [...workers, ...finishing].flatMap((w) =>
    Array.from({ length: w.items }, (_, i) =>
      poolItem(
        {
          key: `${w.id}-${i}`,
          repository: w.repository,
          area: w.area,
          title: READY[(i + Number(w.id.slice(2))) % READY.length]?.[1] ?? '',
          state: 'claimed',
          position: 0,
          worker: w.id,
        },
        now,
      ),
    ),
  );
  const repositories = ['example/app', 'example/infra', 'example/site', 'example/tools'];
  const queued = Array.from({ length: 160 }, (_, i) => {
    const [area, title] = READY[Math.floor(i / 4) % READY.length] ?? ['docs', ''];
    return poolItem(
      {
        key: `q-${i}`,
        repository: repositories[i % repositories.length],
        area,
        title: `${title} (${i + 1})`,
        priority: [30, 50, 75][i % 3],
        position: Math.floor(i / 16) + 1,
        reason: i % 4 === 3 ? 'starter' : 'window',
        enqueued_at: iso(now, 300 - i),
      },
      now,
    );
  });
  const ends = [
    undefined,
    'failed: 1 of 1 tasks did not produce a pull request: the tests failed in the check container',
    'failed: 1 of 1 tasks did not produce a pull request: the runner refused the image',
    'failed: 1 of 1 tasks did not produce a pull request: the runner refused the image',
    'failed: 1 of 1 tasks did not produce a pull request: cancelled',
  ];
  const done = Array.from({ length: 60 }, (_, i) => {
    const [area, title] = READY[i % READY.length] ?? ['docs', ''];
    const reason = ends[i % ends.length];
    return poolItem(
      {
        key: `d-${i}`,
        repository: repositories[i % repositories.length],
        area,
        title,
        state: 'done',
        position: 0,
        done_at: iso(now, 4 + i * 9),
        run_id: 'run-20260101-090000-aaaaaa',
        ...(reason
          ? { reason }
          : { opened: `${repositories[i % repositories.length]}#${120 + i}` }),
      },
      now,
    );
  });
  return poolItems(
    {
      workers,
      finishing,
      others: [
        {
          id: 'run-20260101-090500-ffffff',
          run_id: 'run-20260101-090500-ffffff',
          kind: 'batch',
          repository: 'example/infra',
          title: 'Rotate the log files before the disk fills',
          task_id: 'w-0',
          retry_of: 'run-20260101-080000-eeeeee/w-0',
          ...live(34, 0.9),
          tokens: 1_204_880,
          turns: 31,
          stage: 'write',
          started_at: iso(now, 34),
          items: 1,
        },
        {
          id: 'run-20260101-090600-abcdef',
          run_id: 'run-20260101-090600-abcdef',
          kind: 'single',
          parent_run_id: 'run-20260101-090400-eeeeee',
          started_at: iso(now, 2),
          items: 1,
        },
      ],
      queue: [...claimed, ...queued],
      done,
      holds: [
        {
          repository: 'example/app',
          area: 'api',
          check: 'window',
          detail: 'the seven_day window has 62% left; it allows 4 workers, 4 live',
          every: true,
          at: iso(now, 0.2),
        },
        {
          repository: 'example/tools',
          area: 'api',
          check: 'starter',
          detail: 'the checkout has no commit to start from',
          every: false,
          at: iso(now, 0.2),
        },
      ],
    },
    now,
  );
}

export const poolTriage = (now = Date.now()): PoolTriageBody => ({
  window: {
    why: 'the seven_day window has 62% left for 55.7 h; a worker burns 1.97% of it per hour',
    left: 0.62,
    resets_at: iso(now, -55.7 * 60),
    allowed_workers: 4,
  },
  idle: {
    next: { repository: 'example/app', area: 'api', key: 'example/app/api', priority: 75 },
  },
});

export function poolControl(over: Partial<PoolControlBody> = {}, live = 1): PoolControlBody {
  return {
    paused: false,
    auto: true,
    cores: 8,
    live_workers: live,
    why: `Auto: the capacity check sets the room from the live host (8 cores). Pool workers running: ${live}.`,
    held: [],
    log: [],
    ...over,
  };
}

export interface PoolScenario {
  control?: PoolControlBody;
  items?: PoolItemsBody;
  /** Answers run-now with this refusal instead of starting. */
  runNowRefusal?: string;
  /** Answers run-now with a 409 and this line. */
  runNowConflict?: string;
}

/** `[status, body]` for a pool route, or undefined when the path is not the pool's. */
/** The task view of a busy worker: its usage rises over the last readings. */
export function workerTask(worker: PoolWorkerBody, now = Date.now()) {
  const run = worker.run_id ?? '';
  const total = worker.tokens ?? 0;
  const events = [5, 4, 3, 2, 1, 0].map(
    (back): RunStatus => ({
      contract_version: 'run-status/v1',
      run_id: run,
      status: 'running',
      event: 'session_progress',
      at: iso(Date.parse(worker.last_at ?? worker.started_at), back * 1.3),
      task_id: worker.id,
      stage: worker.stage as RunStatus['stage'],
      turns: (worker.turns ?? 0) - back,
      tokens: total - back * 61_300,
    }),
  );
  events.unshift({
    contract_version: 'run-status/v1',
    run_id: run,
    status: 'running',
    event: 'container_started',
    at: worker.started_at,
    task_id: worker.id,
  });
  const detail = taskDetail(run, worker.id, now);
  return { ...detail, timeline: { available: true, total: events.length, events } };
}

export function poolServer(scenario: PoolScenario, now = Date.now()) {
  const items = scenario.items ?? poolItems({}, now);
  let control = scenario.control ?? poolControl({}, items.workers.length);
  const log = (field: string, old: string, next: string) => {
    control = {
      ...control,
      log: [{ at: new Date().toISOString(), who: 'owner', field, old, new: next }, ...control.log],
    };
  };
  const rationText = (c: PoolControlBody) =>
    c.ration_percent === undefined ? 'auto' : `${c.ration_percent}%`;
  return (path: string, method: string, body: unknown): [number, unknown] | undefined => {
    if (path === '/v1/pool/items' && method === 'GET') return [200, items];
    if (path === '/v1/pool/triage') return [200, poolTriage(now)];
    if (path === '/v1/pool/control') {
      if (method === 'PUT') {
        const change = body as PoolControlChange;
        if (change.paused !== undefined && change.paused !== control.paused) {
          log(
            'paused',
            control.paused ? 'paused' : 'running',
            change.paused ? 'paused' : 'running',
          );
          control = { ...control, paused: change.paused };
        }
        if ('ration_percent' in change) {
          const before = rationText(control);
          const { ration_percent: _old, ...rest } = control;
          control =
            change.ration_percent === null || change.ration_percent === undefined
              ? { ...rest, auto: true }
              : { ...rest, auto: false, ration_percent: change.ration_percent };
          log('ration_percent', before, rationText(control));
        }
      }
      return [200, control];
    }
    const scope = body as PoolScopeBody;
    if (path === '/v1/pool/scopes/hold' && method === 'POST') {
      control = {
        ...control,
        held: [...control.held, { repository: scope.repository, area: scope.area }],
      };
      log(`hold ${scope.repository}/${scope.area}`, 'released', 'held');
      return [200, { ...scope, state: 'held' }];
    }
    if (path === '/v1/pool/scopes/release' && method === 'POST') {
      control = {
        ...control,
        held: control.held.filter(
          (h) => h.repository !== scope.repository || h.area !== scope.area,
        ),
      };
      log(`hold ${scope.repository}/${scope.area}`, 'held', 'released');
      return [200, { ...scope, state: 'released' }];
    }
    if (path === '/v1/pool/scopes/run-now' && method === 'POST') {
      if (scenario.runNowConflict) return [409, { errors: [scenario.runNowConflict] }];
      if (scenario.runNowRefusal)
        return [200, { ...scope, started: false, refused: scenario.runNowRefusal }];
      return [200, { ...scope, started: true, worker: 'worker-2' }];
    }
    const priority = /^\/v1\/pool\/items\/([^/]+)\/priority$/.exec(path);
    if (priority && method === 'PUT')
      return [
        200,
        {
          key: decodeURIComponent(priority[1] ?? ''),
          priority: (body as { priority: number }).priority,
        },
      ];
    return undefined;
  };
}
