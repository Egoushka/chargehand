import { queryOptions, useMutation, useQueryClient } from '@tanstack/react-query';
import { ApiError, call, getJson, problems } from './client';

/** One item of the queue or of what finished, as `GET /v1/pool/items` rows it (`ConsolePoolRead.Row`). */
export interface PoolItemRow {
  key: string;
  source: string;
  repository: string;
  area: string;
  title: string;
  priority: number;
  pull_request: number | null;
  state: 'queued' | 'claimed' | 'waiting' | 'done' | 'cancelled';
  /** The place among the scope's queued items; 1 is next. 0 for any other state. */
  position: number;
  worker: string | null;
  session: string | null;
  kind: string | null;
  /** The check (or `starter`, `lost`, `ceiling`) that last held or released a queued item. */
  reason: string | null;
  enqueued_at: string;
  claimed_at: string | null;
  done_at: string | null;
  finished: boolean;
}

/** A live worker: one per scope at a time. */
export interface PoolWorkerRow {
  id: string;
  repository: string;
  area: string;
  tokens: number;
  started_at: string;
  items: string[];
}

/** `GET /v1/pool/items`. */
export interface PoolItemsBody {
  at: string;
  queue: PoolItemRow[];
  done: PoolItemRow[];
  workers: PoolWorkerRow[];
}

export const poolItemsQuery = (doneSince?: string) =>
  queryOptions({
    queryKey: ['pool', 'items', doneSince],
    queryFn: ({ signal }) =>
      getJson<PoolItemsBody>(
        `/v1/pool/items${doneSince ? `?done_since=${encodeURIComponent(doneSince)}` : ''}`,
        signal,
      ),
    refetchInterval: 5000,
  });

/** One control change, oldest first by the time it reads: who made it, what and the value it replaced. */
export interface PoolControlChange {
  at: string;
  by: string;
  action: 'ration' | 'pause' | 'resume' | 'hold' | 'release' | 'priority' | 'run-now';
  repository?: string;
  area?: string;
  old_value?: unknown;
  new_value?: unknown;
}

/** A scope the owner is holding back, or one the pool itself judges stuck. */
export interface PoolScopeFlag {
  repository: string;
  area: string;
  reason: string;
  since: string;
}

/**
 * `GET /v1/pool/control` (planned by the `pool-control` item; not yet merged, so this screen shows "the pool's
 * control is not available yet" until the route answers). `ration_percent` is null while `auto` chooses the
 * derived default; `effective_cores_why` is the one-line reason for `effective_cores` beside whichever is in force.
 */
export interface PoolControlBody {
  contract_version: 'pool-control/v1';
  host_cores: number;
  ration_percent: number | null;
  auto: boolean;
  effective_cores: number;
  effective_cores_why: string;
  paused: boolean;
  ci_runs_waiting: number;
  host_load_percent: number | null;
  held: PoolScopeFlag[];
  stale: PoolScopeFlag[];
  changes: PoolControlChange[];
}

export const poolControlQuery = () =>
  queryOptions({
    queryKey: ['pool', 'control'],
    queryFn: ({ signal }) => getJson<PoolControlBody>('/v1/pool/control', signal),
    refetchInterval: 5000,
  });

export interface PoolControlChangeInput {
  ration_percent?: number | null;
  auto?: boolean;
  paused?: boolean;
}

function invalidatePool(queryClient: ReturnType<typeof useQueryClient>) {
  return Promise.all([
    queryClient.invalidateQueries({ queryKey: ['pool', 'control'] }),
    queryClient.invalidateQueries({ queryKey: ['pool', 'items'] }),
  ]);
}

async function post<T>(path: string, body?: unknown): Promise<T> {
  const reply = await call<T>(path, { method: 'POST', body });
  if (!reply.ok) throw new ApiError(reply.status, problems(reply));
  return reply.data;
}

const scopePath = (repository: string, area: string, action: string) =>
  `/v1/pool/scopes/${encodeURIComponent(repository)}/${encodeURIComponent(area)}/${action}`;

/** `PUT /v1/pool/control`: the owner's ration (or `auto`) and the plain pause switch. */
export function useSetPoolControl() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async (change: PoolControlChangeInput) => {
      const reply = await call<PoolControlBody>('/v1/pool/control', { method: 'PUT', body: change });
      if (!reply.ok) throw new ApiError(reply.status, problems(reply));
      return reply.data;
    },
    onSuccess: (body) => {
      queryClient.setQueryData(poolControlQuery().queryKey, body);
      return queryClient.invalidateQueries({ queryKey: ['pool', 'items'] });
    },
  });
}

/** `POST /v1/pool/scopes/{repo}/{area}/hold`: every queued item of the scope waits until Release. */
export function useHoldScope() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ repository, area }: { repository: string; area: string }) =>
      post<PoolControlBody>(scopePath(repository, area, 'hold')),
    onSuccess: () => invalidatePool(queryClient),
  });
}

/** `POST /v1/pool/scopes/{repo}/{area}/release`: undoes a hold (the owner's or the pool's own). */
export function useReleaseScope() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ repository, area }: { repository: string; area: string }) =>
      post<PoolControlBody>(scopePath(repository, area, 'release')),
    onSuccess: () => invalidatePool(queryClient),
  });
}

/** `POST /v1/pool/scopes/{repo}/{area}/priority`: moves every queued item of the scope up or down one step. */
export function useBumpScopePriority() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({
      repository,
      area,
      delta,
    }: {
      repository: string;
      area: string;
      delta: 1 | -1;
    }) => post<PoolControlBody>(scopePath(repository, area, 'priority'), { delta }),
    onSuccess: () => invalidatePool(queryClient),
  });
}

/** `POST /v1/pool/scopes/{repo}/{area}/run-now`: starts the scope ahead of its place in the line. */
export function useRunScopeNow() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ repository, area }: { repository: string; area: string }) =>
      post<PoolControlBody>(scopePath(repository, area, 'run-now')),
    onSuccess: () => invalidatePool(queryClient),
  });
}

/** `POST /v1/pool/workers/{id}/stop`: ends the worker's turn; it leaves a resume card for its successor (ADR 0099). */
export function useStopWorker() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id }: { id: string }) => post<{ stopped: boolean }>(`/v1/pool/workers/${encodeURIComponent(id)}/stop`),
    onSuccess: () => invalidatePool(queryClient),
  });
}
