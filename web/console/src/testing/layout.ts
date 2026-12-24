import { vi } from 'vitest';

/** happy-dom has no layout: give the scroll box a height and every row one, so a virtual list has something to measure. */
export function layout(box = 640, row = 32) {
  // TanStack Virtual reads the box from client*, the rows from offset*.
  for (const height of ['offsetHeight', 'clientHeight'] as const)
    vi.spyOn(HTMLElement.prototype, height, 'get').mockImplementation(function (this: HTMLElement) {
      return this.classList.contains('tbl__scroll') ? box : row;
    });
  for (const width of ['offsetWidth', 'clientWidth'] as const)
    vi.spyOn(HTMLElement.prototype, width, 'get').mockReturnValue(1000);
}
