// Server answers for the Pool screen, with invented repositories. `poolServer` keeps the owner's control state the way the server does.
import type {
  PoolControlBody,
  PoolControlChange,
  PoolItemBody,
  PoolItemsBody,
  PoolScopeBody,
} from '../api/pool';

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
        repository: 'example/app',
        area: 'api',
        tokens: 18_400,
        started_at: iso(now, 12),
        items: 1,
      },
    ],
    ...over,
  };
}

export function poolControl(over: Partial<PoolControlBody> = {}): PoolControlBody {
  return {
    paused: false,
    auto: true,
    cores: 8,
    live_workers: 1,
    why: 'auto: the capacity check derives the room from the live host (8 cores); 1 worker(s) running',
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
export function poolServer(scenario: PoolScenario, now = Date.now()) {
  let control = scenario.control ?? poolControl();
  const items = scenario.items ?? poolItems({}, now);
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
