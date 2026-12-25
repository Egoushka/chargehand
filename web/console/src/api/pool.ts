import { queryOptions, useMutation, useQueryClient } from '@tanstack/react-query';
import { ApiError, call, getJson, problems, type Reply } from './client';

/** One repository and area: the pool starts and holds work by scope. Areas contain slashes, so a scope travels in a request body. */
export interface PoolScopeBody {
  repository: string;
  area: string;
}

export interface PoolChangeBody {
  at: string;
  who: string;
  field: string;
  old: string;
  new: string;
}

/** `GET /v1/pool/control`: the owner's pause and ration, what they allow now and why, the held areas and the newest changes. */
export interface PoolControlBody {
  paused: boolean;
  /** Left out when the ration is auto. */
  ration_percent?: number;
  auto: boolean;
  cores: number;
  /** Left out when the ration is auto: the capacity check derives the room then. */
  allowed_workers?: number;
  live_workers: number;
  why: string;
  held: PoolScopeBody[];
  log: PoolChangeBody[];
}

export interface PoolItemBody {
  key: string;
  repository: string;
  area: string;
  title: string;
  priority: number;
  state: string;
  /** The place among the scope's queued items; 1 starts first, 0 for any other state. */
  position: number;
  kind?: string;
  /** Why a queued item waits: the check that holds it. */
  reason?: string;
  enqueued_at: string;
  done_at?: string;
}

export interface PoolWorkerBody extends PoolScopeBody {
  id: string;
  /** Every token the worker's model has processed so far, cache included; left out while nothing has measured it. */
  tokens?: number;
  started_at: string;
  items: number;
}

/** `GET /v1/pool/items`: the open items, the ones finished today and the live workers. */
export interface PoolItemsBody {
  at: string;
  queue: PoolItemBody[];
  done: PoolItemBody[];
  workers: PoolWorkerBody[];
}

/** What `PUT /v1/pool/control` takes: a field left out stays; `ration_percent: null` is auto. */
export interface PoolControlChange {
  paused?: boolean;
  ration_percent?: number | null;
}

export type PoolScopeAction = 'hold' | 'release' | 'run-now';

/** What run-now answers: started, or the starter's own refusal. */
export interface PoolRunNowBody extends PoolScopeBody {
  started: boolean;
  worker?: string;
  refused?: string;
}

export const poolControlQuery = () =>
  queryOptions({
    queryKey: ['pool', 'control'],
    queryFn: ({ signal }) => getJson<PoolControlBody>('/v1/pool/control', signal),
    // Workers start and finish while the page is open.
    refetchInterval: 10_000,
  });

export const poolItemsQuery = () =>
  queryOptions({
    queryKey: ['pool', 'items'],
    queryFn: ({ signal }) => getJson<PoolItemsBody>('/v1/pool/items', signal),
    refetchInterval: 10_000,
  });

/** After any write the screen reads both answers again: a hold changes the queue's reasons and a priority its order. */
function usePoolWrite<TBody, TVars>(
  send: (vars: TVars) => Promise<Reply<TBody>>,
  onBody?: (body: TBody, queryClient: ReturnType<typeof useQueryClient>) => void,
) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async (vars: TVars) => {
      const reply = await send(vars);
      if (!reply.ok) throw new ApiError(reply.status, problems(reply));
      return reply.data;
    },
    onSuccess: (body) => onBody?.(body, queryClient),
    onSettled: () => queryClient.invalidateQueries({ queryKey: ['pool'] }),
  });
}

/** Pauses, resumes or sets the ration; the answer is the control state again. */
export function usePoolControl() {
  return usePoolWrite<PoolControlBody, PoolControlChange>(
    (change) => call<PoolControlBody>('/v1/pool/control', { method: 'PUT', body: change }),
    (body, queryClient) => queryClient.setQueryData(poolControlQuery().queryKey, body),
  );
}

/** Holds, releases or starts one scope now. */
export function usePoolScope(action: PoolScopeAction) {
  return usePoolWrite<PoolRunNowBody | { state: string }, PoolScopeBody>((scope) =>
    call(`/v1/pool/scopes/${action}`, { method: 'POST', body: scope }),
  );
}

/** Sets one item's priority, 0 to 100. */
export function usePoolItemPriority() {
  return usePoolWrite<{ key: string; priority: number }, { key: string; priority: number }>(
    ({ key, priority }) =>
      call(`/v1/pool/items/${encodeURIComponent(key)}/priority`, {
        method: 'PUT',
        body: { priority },
      }),
  );
}
