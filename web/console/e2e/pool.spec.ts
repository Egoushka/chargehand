import { expect, test } from '@playwright/test';
import type { PoolWorkerBody } from '../src/api/pool';
import { busyPool, workerTask } from '../src/testing/pool';
import { SIZES, settle, shot, sidewaysScroll, violations } from './looks.ts';
import { listenForViolations, mockApi, signIn, watch } from './mock.ts';

// The Pool screen pauses the pool, holds an area and starts one now; each look passes axe with no serious or critical violation
// and has no sideways scroll.
for (const [device, viewport] of Object.entries(SIZES)) {
  for (const scheme of ['dark', 'light'] as const) {
    test.describe(`${device}, ${scheme}`, () => {
      test.use({ viewport, colorScheme: scheme });

      test.beforeEach(async ({ page }) => {
        await listenForViolations(page);
      });

      test('Pool pauses, holds an area and runs one now', async ({ page }) => {
        const mock = await mockApi(page);
        const seen = watch(page);
        await signIn(page, '/console/pool');
        await expect(page.getByRole('heading', { level: 1, name: 'Pool' })).toBeVisible();
        await expect(page.getByRole('region', { name: 'Running' })).toContainText('18.4k tokens');
        await settle(page);
        await shot(page, `pool-${device}-${scheme}`);
        expect(await violations(page)).toEqual([]);
        expect(await sidewaysScroll(page)).toBeLessThanOrEqual(0);

        await page.getByRole('button', { name: 'Pause pool' }).click();
        await expect(page.getByRole('button', { name: 'Resume pool' })).toBeVisible();
        await page.getByRole('button', { name: 'Hold example/infra · ci' }).click();
        await expect(
          page.getByRole('button', { name: 'Release example/infra · ci' }),
        ).toBeVisible();
        await page.getByRole('button', { name: 'Run now: example/app · docs' }).click();
        await expect(
          page.getByText('Started worker worker-2 for example/app · docs.'),
        ).toBeVisible();
        await settle(page);
        await shot(page, `pool-changed-${device}-${scheme}`);
        expect(await violations(page)).toEqual([]);
        expect(await sidewaysScroll(page)).toBeLessThanOrEqual(0);

        const sent = (path: string) =>
          mock.calls.filter((c) => c.method !== 'GET' && c.path === path);
        expect(sent('/v1/pool/control')[0]?.body).toEqual({ paused: true });
        expect(sent('/v1/pool/scopes/hold')[0]?.body).toEqual({
          repository: 'example/infra',
          area: 'ci',
        });
        expect(sent('/v1/pool/scopes/run-now')).toHaveLength(1);
        expect(await seen.finish()).toEqual([]);
      });
    });
  }
}

// The two widths the owner reads the pool at, with a busy evening: 4 workers, 160 waiting, 60 finished.
for (const [name, viewport] of Object.entries({
  1440: { width: 1440, height: 900 },
  390: { width: 390, height: 844 },
})) {
  test.describe(`busy pool at ${name}`, () => {
    test.use({ viewport, colorScheme: 'dark' });

    test('a worker opens from the keyboard and shows what it does', async ({ page }) => {
      await listenForViolations(page);
      const items = busyPool();
      const first = items.workers[2] as PoolWorkerBody;
      const task = `/v1/batches/${first.run_id}/tasks/${first.id}`;
      await mockApi(page, {
        pool: { items },
        replies: { [task]: { body: workerTask(first) } },
      });
      const seen = watch(page);
      await signIn(page, '/console/pool');
      await expect(page.getByRole('region', { name: 'Running' })).toContainText('tokens');
      await settle(page);
      await shot(page, `pool-busy-${name}`);
      expect(await violations(page)).toEqual([]);
      expect(await sidewaysScroll(page)).toBeLessThanOrEqual(0);

      await page.keyboard.press('j');
      await page.keyboard.press('Enter');
      await expect(page.getByRole('button', { name: /^Stop the worker on/ })).toBeVisible();
      await expect(page.getByRole('region', { name: 'Recent events' })).toBeVisible();
      await settle(page);
      await shot(page, `pool-busy-open-${name}`);
      expect(await violations(page)).toEqual([]);
      expect(await sidewaysScroll(page)).toBeLessThanOrEqual(0);
      expect(await seen.finish()).toEqual([]);
    });
  });
}
