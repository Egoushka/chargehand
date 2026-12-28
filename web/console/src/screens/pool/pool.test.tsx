import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { me } from '../../testing/fixtures';
import { busyPool, poolControl, poolItem, poolItems } from '../../testing/pool';
import { renderConsole } from '../../testing/render';
import { serveApi } from '../../testing/server';
import { plainWindows, queueGroups, stepPriority } from './model';

const open = async (scenario = {}) => {
  const api = serveApi(scenario);
  renderConsole('/console/pool');
  await screen.findByRole('heading', { name: 'Waiting' });
  return api;
};

const writes = (api: ReturnType<typeof serveApi>, path: string) =>
  api.calls.filter((c) => c.method !== 'GET' && c.path === path);

describe('the Pool screen', () => {
  it('lists the workers with what they do, the waiting scopes with their reason, and how today ended', async () => {
    await open();
    const running = screen.getByRole('region', { name: 'Running' });
    expect(within(running).getByText('example/app · api')).toBeTruthy();
    expect(within(running).getByText('Answer 404 for a missing user')).toBeTruthy();
    expect(within(running).getByText('18.4k tokens')).toBeTruthy();
    expect(within(running).getByText('14 turns')).toBeTruthy();
    expect(within(running).getByText('Moving')).toBeTruthy();
    expect(within(running).getByText(/Measured on 854 silences/)).toBeTruthy();
    const waiting = screen.getByRole('region', { name: 'Waiting' });
    expect(within(waiting).getByText('Next: Fix the typo in the readme')).toBeTruthy();
    expect(within(waiting).getByText(/waits: the ration is used up/)).toBeTruthy();
    expect(
      within(screen.getByRole('region', { name: 'Finished today' })).getByText('Bump a dependency'),
    ).toBeTruthy();
  });

  it('counts and marks the running batches the pool does not carry', async () => {
    const items = poolItems({
      others: [
        {
          id: 'run-9',
          run_id: 'run-9',
          kind: 'batch',
          repository: 'example/infra',
          title: 'Rotate the logs',
          task_id: 'w-0',
          retry_of: 'run-8/w-0',
          items: 1,
        },
      ],
    });
    await open({ pool: { items } });
    const running = screen.getByRole('region', { name: 'Running' });
    expect(within(running).getByText('Retried batch')).toBeTruthy();
    expect(within(running).getByText('Rotate the logs')).toBeTruthy();
    expect(screen.getByText(/^2 running/)).toBeTruthy();
  });

  it('opens a worker for its events and stops it only after asking', async () => {
    const api = await open();
    const head = () => screen.getByRole('button', { name: /Answer 404 for a missing user/ });
    expect(head().getAttribute('aria-expanded')).toBe('false');
    fireEvent.click(head());
    expect(head().getAttribute('aria-expanded')).toBe('true');
    expect(screen.getByRole('link', { name: 'Open its batch' }).getAttribute('href')).toContain(
      'run-20260101-090000-aaaaaa',
    );
    fireEvent.click(screen.getByRole('button', { name: 'Stop the worker on example/app · api' }));
    const cancelPath = '/v1/runs/run-20260101-090000-aaaaaa/cancel';
    expect(writes(api, cancelPath)).toHaveLength(0);
    fireEvent.click(await screen.findByRole('button', { name: 'Stop the worker' }));
    await waitFor(() => expect(writes(api, cancelPath)).toHaveLength(1));
  });

  it('moves between rows with j and k and closes them with Escape', async () => {
    await open();
    fireEvent.keyDown(document.body, { key: 'j' });
    const worker = screen.getByRole('button', { name: /Answer 404 for a missing user/ });
    expect(document.activeElement).toBe(worker);
    fireEvent.click(worker);
    fireEvent.keyDown(document.body, { key: 'j' });
    expect(document.activeElement?.textContent).toContain('example/app · docs');
    fireEvent.keyDown(document.body, { key: 'k' });
    expect(document.activeElement).toBe(worker);
    fireEvent.keyDown(document.body, { key: 'Escape' });
    expect(worker.getAttribute('aria-expanded')).toBe('false');
  });

  it('filters every list by repository, and the waiting one by its cause', async () => {
    await open({ pool: { items: busyPool() } });
    const waiting = () => screen.getByRole('region', { name: 'Waiting' });
    expect(within(waiting()).getByText('160')).toBeTruthy();
    fireEvent.click(
      within(waiting()).getByRole('button', { name: '40 · the last start was refused' }),
    );
    expect(within(waiting()).getByText('40')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Clear filter' }));
    fireEvent.change(screen.getByRole('combobox', { name: 'Repository' }), {
      target: { value: 'example/infra' },
    });
    expect(within(waiting()).getByText('40')).toBeTruthy();
    const running = screen.getByRole('region', { name: 'Running' });
    expect(within(running).getByText('Quiet 4m 12s')).toBeTruthy();
    expect(within(running).queryByText('example/app · api')).toBeNull();
  });

  it('says a worker is not measured yet instead of showing 0 tokens', async () => {
    const items = poolItems();
    await open({
      pool: { items: { ...items, workers: items.workers.map(({ tokens: _, ...w }) => w) } },
    });
    const now = screen.getByRole('region', { name: 'Running' });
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
    const slider = () => screen.queryByRole('slider', { name: /Ration/ });
    expect(slider()).toBeNull();
    expect(screen.queryByRole('button', { name: 'Set ration' })).toBeNull();
    fireEvent.click(screen.getByRole('switch', { name: 'Auto ration' }));
    await waitFor(() => expect(writes(api, '/v1/pool/control')).toHaveLength(1));
    expect(writes(api, '/v1/pool/control')[0]?.body).toEqual({ ration_percent: 100 });
    fireEvent.change(await screen.findByRole('slider', { name: /Ration/ }), {
      target: { value: '40' },
    });
    expect(writes(api, '/v1/pool/control')).toHaveLength(1);
    fireEvent.click(screen.getByRole('button', { name: 'Set ration' }));
    await waitFor(() => expect(writes(api, '/v1/pool/control')).toHaveLength(2));
    expect(writes(api, '/v1/pool/control')[1]?.body).toEqual({ ration_percent: 40 });
    fireEvent.click(screen.getByRole('switch', { name: 'Auto ration' }));
    await waitFor(() => expect(writes(api, '/v1/pool/control')).toHaveLength(3));
    expect(writes(api, '/v1/pool/control')[2]?.body).toEqual({ ration_percent: null });
  });

  it('says in the open row why a worker is called stuck, from the measured silences', async () => {
    await open({ pool: { items: busyPool() } });
    const running = screen.getByRole('region', { name: 'Running' });
    expect(within(running).queryByText(/earlier silences/)).toBeNull();
    fireEvent.click(within(running).getByRole('button', { name: /Stuck\?/ }));
    expect(
      within(running).getByText(/Of 854 earlier silences that ended, 99% were over/),
    ).toBeTruthy();
  });

  it('holds an area, lists it under Held, and releases it', async () => {
    const api = await open();
    expect(screen.queryByRole('region', { name: 'Held' })).toBeNull();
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
    fireEvent.click(screen.getByRole('button', { name: /^example\/app · docs/ }));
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
  it('names a subscription window by its length', () => {
    expect(plainWindows('the seven_day window has 62% left')).toBe('the 7-day window has 62% left');
  });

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
