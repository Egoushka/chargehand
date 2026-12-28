import { describe, expect, it } from 'vitest';
import type { PoolQuietBody, PoolWorkerBody } from '../../api/pool';
import { poolItem } from '../../testing/pool';
import {
  besideThePool,
  byUrgency,
  failureCauses,
  finishOf,
  matches,
  NO_FILTERS,
  pace,
  pullRequestLink,
  waitCauses,
} from './live';
import { queueGroups } from './model';

const NOW = Date.parse('2026-01-01T12:00:00Z');
const quiet: PoolQuietBody = { quiet_seconds: 180, stuck_seconds: 600, samples: 850 };
const worker = (over: Partial<PoolWorkerBody> = {}): PoolWorkerBody => ({
  id: 'w-1',
  repository: 'example/app',
  area: 'api',
  started_at: '2026-01-01T11:00:00Z',
  items: 1,
  ...over,
});
const silent = (seconds: number) => ({ last_at: new Date(NOW - seconds * 1000).toISOString() });

describe('running work beside the pool', () => {
  it('says that a batch is a retry and keeps its task for the task page', () => {
    const row = besideThePool({
      id: 'run-2',
      run_id: 'run-2',
      kind: 'batch',
      title: 'Rotate the logs',
      task_id: 'w-0',
      retry_of: 'run-1/w-0',
      items: 1,
    });
    expect(row).toMatchObject({ beside: 'Retried batch', title: 'Rotate the logs', task: 'w-0' });
    expect(besideThePool({ id: 'run-3', kind: 'single', items: 1 })).toMatchObject({
      beside: 'Single run',
      title: 'Run run-3',
    });
  });

  it('puts stuck work first and keeps the order of the rest', () => {
    const rows = [20, 200, 700, 10].map((s) => ({
      worker: worker({ id: `s${s}`, ...silent(s) }),
      items: [],
    }));
    expect(byUrgency(rows, quiet, NOW).map((r) => r.worker.id)).toEqual([
      's700',
      's200',
      's20',
      's10',
    ]);
  });
});

describe('whether a worker moves', () => {
  it('compares its silence with the measured line', () => {
    expect(pace(worker(silent(20)), quiet, NOW)).toBe('moving');
    expect(pace(worker(silent(200)), quiet, NOW)).toBe('quiet');
    expect(pace(worker(silent(700)), quiet, NOW)).toBe('stuck');
  });

  it('gives no verdict without a line, without a sign of life, or while chargehand checks the branch', () => {
    expect(pace(worker(silent(700)), undefined, NOW)).toBeUndefined();
    expect(pace(worker(), quiet, NOW)).toBeUndefined();
    expect(pace(worker({ ...silent(700), phase: 'verify_started' }), quiet, NOW)).toBeUndefined();
  });
});

describe('how an item ended', () => {
  const end = (reason?: string, state = 'done') => finishOf(poolItem({ state, reason }));

  it('reads done, failed and cancelled from the state and the reason', () => {
    expect(end().outcome).toBe('done');
    expect(end('split into batches of five', 'cancelled')).toMatchObject({
      outcome: 'cancelled',
      why: 'split into batches of five',
    });
    expect(end('failed: 1 of 1 tasks did not produce a pull request: cancelled').outcome).toBe(
      'cancelled',
    );
    expect(
      end('failed: 1 of 1 tasks did not produce a pull request: the tests failed'),
    ).toMatchObject({ outcome: 'failed', why: 'the tests failed' });
    expect(end('failed: lost')).toMatchObject({ outcome: 'failed', why: 'lost' });
  });

  it('counts failures by cause, the biggest first', () => {
    const ends = ['failed: lost', 'failed: full', 'failed: full', undefined].map((r) => end(r));
    expect(failureCauses(ends)).toEqual([
      { why: 'full', count: 2 },
      { why: 'lost', count: 1 },
    ]);
  });

  it('links only a whole pull request name', () => {
    expect(pullRequestLink('example/app#7')?.href).toBe('https://github.com/example/app/pull/7');
    expect(pullRequestLink('javascript:alert(1)#7')).toBeUndefined();
  });
});

describe('why items wait', () => {
  it('counts each check once per item and carries its own words', () => {
    const groups = queueGroups(
      [
        poolItem({ key: 'a', reason: 'window' }),
        poolItem({ key: 'b', reason: 'window', area: 'api' }),
        poolItem({ key: 'c', reason: 'starter', area: 'ci' }),
      ],
      [],
    );
    const hold = { repository: 'example/app', at: '2026-01-01T12:00:00Z' };
    expect(
      waitCauses(groups, [
        { ...hold, area: 'docs', check: 'window', detail: '62% left', every: true },
        { ...hold, area: 'other', check: 'starter', detail: 'not this scope', every: false },
      ]),
    ).toEqual([
      { reason: 'window', count: 2, details: ['62% left'] },
      { reason: 'starter', count: 1, details: [] },
    ]);
  });
});

describe('the filter', () => {
  it('needs the repository, the area and every typed word', () => {
    const scope = { repository: 'example/app', area: 'api' };
    expect(matches({ ...NO_FILTERS, text: 'login app' }, scope, ['Fix the login'])).toBe(true);
    expect(matches({ ...NO_FILTERS, text: 'login infra' }, scope, ['Fix the login'])).toBe(false);
    expect(matches({ ...NO_FILTERS, area: 'docs' }, scope, [])).toBe(false);
  });
});
