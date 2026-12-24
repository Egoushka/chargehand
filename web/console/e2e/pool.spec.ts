import { expect, test } from '@playwright/test';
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
        await expect(page.getByText('Fix the typo in the readme')).toBeVisible();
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
