import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { me } from '../../testing/fixtures';
import { poolControl, poolItem, poolItems } from '../../testing/pool';
import { renderConsole } from '../../testing/render';
import { serveApi } from '../../testing/server';
import { queueGroups, stepPriority } from './model';

const open = async (scenario = {}) => {
  const api = serveApi(scenario);
  renderConsole('/console/pool');
  await screen.findByRole('heading', { name: 'Waiting' });
  return api;
};

const writes = (api: ReturnType<typeof serveApi>, path: string) =>
  api.calls.filter((c) => c.method !== 'GET' && c.path === path);

describe('the Pool screen', () => {
  it('lists the workers, the waiting items by scope with their reason, and what finished today', async () => {
    await open();
    const now = screen.getByRole('region', { name: 'Now' });
    expect(within(now).getByText('example/app · api')).toBeTruthy();
    expect(within(now).getByText('18.4k tokens')).toBeTruthy();
    const waiting = screen.getByRole('region', { name: 'Waiting' });
    expect(within(waiting).getByText('Fix the typo in the readme')).toBeTruthy();
    expect(within(waiting).getByText(/waits: the ration is used up/)).toBeTruthy();
    expect(
      within(screen.getByRole('region', { name: 'Done today' })).getByText('Bump a dependency'),
    ).toBeTruthy();
  });

  it('says a worker is not measured yet instead of showing 0 tokens', async () => {
    const items = poolItems();
    await open({
      pool: { items: { ...items, workers: items.workers.map(({ tokens: _, ...w }) => w) } },
    });
    const now = screen.getByRole('region', { name: 'Now' });
    expect(within(now).getByText('tokens not measured yet')).toBeTruthy();
    expect(within(now).queryByText(/\b0 tokens/)).toBeNull();
  });

  it('pauses and resumes the pool', async () => {
    const api = await open();
    fireEvent.click(screen.getByRole('button', { name: 'Pause pool' }));
    await screen.findByRole('button', { name: 'Resume pool' });
    expect(writes(api, '/v1/pool/control')[0]?.body).toEqual({ paused: true });
    expect(screen.getByText('No worker starts. The ones already running finish.')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Resume pool' }));
    await screen.findByRole('button', { name: 'Pause pool' });
    expect(writes(api, '/v1/pool/control')[1]?.body).toEqual({ paused: false });
  });

  it('sets the ration only when Set ration is pressed, and auto sends null', async () => {
    const api = await open();
    const slider = () => screen.getByRole('slider', { name: /Ration/ }) as HTMLInputElement;
    expect(slider().disabled).toBe(true);
    fireEvent.click(screen.getByRole('switch', { name: 'Auto ration' }));
    await waitFor(() => expect(writes(api, '/v1/pool/control')).toHaveLength(1));
    expect(writes(api, '/v1/pool/control')[0]?.body).toEqual({ ration_percent: 100 });
    await waitFor(() => expect(slider().disabled).toBe(false));
    fireEvent.change(slider(), { target: { value: '40' } });
    expect(writes(api, '/v1/pool/control')).toHaveLength(1);
    fireEvent.click(screen.getByRole('button', { name: 'Set ration' }));
    await waitFor(() => expect(writes(api, '/v1/pool/control')).toHaveLength(2));
    expect(writes(api, '/v1/pool/control')[1]?.body).toEqual({ ration_percent: 40 });
    fireEvent.click(screen.getByRole('switch', { name: 'Auto ration' }));
    await waitFor(() => expect(writes(api, '/v1/pool/control')).toHaveLength(3));
    expect(writes(api, '/v1/pool/control')[2]?.body).toEqual({ ration_percent: null });
  });

  it('holds an area, lists it under Held, and releases it', async () => {
    const api = await open();
    fireEvent.click(screen.getByRole('button', { name: 'Hold example/infra · ci' }));
    const held = await screen.findByRole('button', { name: 'Release example/infra · ci' });
    expect(writes(api, '/v1/pool/scopes/hold')[0]?.body).toEqual({
      repository: 'example/infra',
      area: 'ci',
    });
    expect(screen.queryByRole('button', { name: 'Hold example/infra · ci' })).toBeNull();
    fireEvent.click(held);
    await screen.findByRole('button', { name: 'Hold example/infra · ci' });
    expect(writes(api, '/v1/pool/scopes/release')).toHaveLength(1);
    expect(screen.getAllByText('hold example/infra/ci')).toHaveLength(2);
  });

  it('raises and lowers an item one step', async () => {
    const api = await open();
    fireEvent.click(
      screen.getByRole('button', { name: 'Raise priority of Fix the typo in the readme' }),
    );
    await waitFor(() => expect(writes(api, '/v1/pool/items/item-1/priority')).toHaveLength(1));
    expect(writes(api, '/v1/pool/items/item-1/priority')[0]?.body).toEqual({ priority: 60 });
    fireEvent.click(screen.getByRole('button', { name: 'Lower priority of Second doc fix' }));
    await waitFor(() => expect(writes(api, '/v1/pool/items/item-2/priority')).toHaveLength(1));
    expect(writes(api, '/v1/pool/items/item-2/priority')[0]?.body).toEqual({ priority: 30 });
  });

  it('says a run now started, and shows the starter’s own refusal', async () => {
    const api = await open();
    fireEvent.click(screen.getByRole('button', { name: 'Run now: example/app · docs' }));
    expect(await screen.findByText('Started worker worker-2 for example/app · docs.')).toBeTruthy();
    expect(writes(api, '/v1/pool/scopes/run-now')[0]?.body).toEqual({
      repository: 'example/app',
      area: 'docs',
    });
  });

  it('shows a refused run now with the reason', async () => {
    await open({ pool: { runNowRefusal: 'the account’s dollar cap is spent' } });
    fireEvent.click(screen.getByRole('button', { name: 'Run now: example/app · docs' }));
    expect(
      await screen.findByText(
        'example/app · docs was not started: the account’s dollar cap is spent',
      ),
    ).toBeTruthy();
  });

  it('shows the server’s line when a worker is already live', async () => {
    await open({ pool: { runNowConflict: 'a worker is already running in example/app' } });
    fireEvent.click(screen.getByRole('button', { name: 'Run now: example/app · docs' }));
    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toContain('a worker is already running in example/app');
  });

  it('shows the change log with who and old to new', async () => {
    await open({
      pool: {
        control: poolControl({
          log: [
            {
              at: new Date().toISOString(),
              who: 'owner',
              field: 'ration_percent',
              old: 'auto',
              new: '50%',
            },
          ],
        }),
      },
    });
    const changes = screen.getByRole('region', { name: 'Changes' });
    expect(within(changes).getByText('Ration')).toBeTruthy();
    expect(within(changes).getByText('auto → 50%')).toBeTruthy();
  });
});

describe('the Pool screen for an account', () => {
  it('says the screen is owner only and never calls the pool', async () => {
    const { calls } = serveApi({ me: me({ name: 'ci-bot', owner: false }) });
    renderConsole('/console/pool');
    expect(await screen.findByText('This screen needs the owner key')).toBeTruthy();
    expect(screen.getByText('GET /v1/pool/control')).toBeTruthy();
    expect(calls.some((c) => c.path.startsWith('/v1/pool'))).toBe(false);
  });
});

describe('the pool queue model', () => {
  it('steps a priority by ten and keeps it from 0 to 100', () => {
    expect(stepPriority(50, 1)).toBe(60);
    expect(stepPriority(95, 1)).toBe(100);
    expect(stepPriority(100, 1)).toBe(100);
    expect(stepPriority(5, -1)).toBe(0);
  });

  it('groups queued items by scope, leaves out held areas and named-session items, and ranks by priority', () => {
    const queue = [
      poolItem({ key: 'a', area: 'docs', priority: 20 }),
      poolItem({ key: 'b', area: 'ci', priority: 70 }),
      poolItem({ key: 'c', area: 'docs', priority: 30, position: 2 }),
      poolItem({ key: 'd', area: 'held', priority: 99 }),
      poolItem({ key: 'e', area: 'named', priority: 99, kind: 'session' }),
      poolItem({ key: 'f', area: 'docs', state: 'running' }),
    ];
    const groups = queueGroups(queue, [{ repository: 'example/app', area: 'held' }]);
    expect(groups.map((g) => [g.area, g.priority, g.items.map((i) => i.key)])).toEqual([
      ['ci', 70, ['b']],
      ['docs', 30, ['a', 'c']],
    ]);
  });
});
