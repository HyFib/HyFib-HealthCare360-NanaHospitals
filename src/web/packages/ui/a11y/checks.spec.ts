import { expect, test, type Page } from '@playwright/test';
import {
  browserAxeViolations,
  clippedBadges,
  fitProblems,
  focusProblems,
  wrappedBadges,
  wrappedText,
} from '../src/testing/browser';

// The browser checks themselves (src/testing/browser.ts): what they fail on and what they leave alone, on small pages
// of their own. The apps' screens are checked with them in apps/*/a11y.

const page = (body: string) =>
  `<!doctype html><html lang="en"><head><title>Check</title></head><body>${body}</body></html>`;

async function show(target: Page, body: string) {
  await target.setContent(page(`<main>${body}</main>`));
}

const ids = async (target: Page) => (await browserAxeViolations(target)).map((violation) => violation.id);

test.describe('axe-core in the browser', () => {
  test('passes a page without problems', async ({ page: target }) => {
    await show(target, '<h1>Patients</h1><label>Name <input></label><button type="button">Save</button>');
    expect(await browserAxeViolations(target)).toEqual([]);
  });

  test('fails on text without enough contrast', async ({ page: target }) => {
    await show(target, '<h1>Patients</h1><p style="color: #999; background: #fff">Fever for three days</p>');
    expect(await ids(target)).toContain('color-contrast');
  });

  test('fails on targets smaller than 24 px with others close by (WCAG 2.2)', async ({ page: target }) => {
    const button = (name: string) =>
      `<button type="button" aria-label="${name}" style="width: 16px; height: 16px; padding: 0; margin: 0"></button>`;
    await show(target, `<h1>Patients</h1><div style="display: flex">${button('Edit')}${button('Delete')}</div>`);
    expect(await ids(target)).toContain('target-size');
  });

  test('measures text on a gradient against each of its colour stops', async ({ page: target }) => {
    const panel = (from: string, to: string) =>
      `<div style="background: linear-gradient(145deg, ${from}, ${to}); color: #fff; padding: 16px">` +
      '<p>One connected system for the whole hospital</p></div>';
    await show(target, `<h1>Sign in</h1>${panel('#064F6B', '#016D95')}`);
    expect(await browserAxeViolations(target)).toEqual([]);

    await show(target, `<h1>Sign in</h1>${panel('#064F6B', '#4A9AC0')}`);
    const [violation] = await browserAxeViolations(target);
    expect(violation?.id).toBe('color-contrast');
    expect(violation?.nodes[0]?.summary).toMatch(/on the gradient/);
  });
});

test.describe('the focus walk', () => {
  test('passes focus the browser or the page draws', async ({ page: target }) => {
    await show(
      target,
      '<style>.ring { position: relative; outline: none } .ring:focus-visible::after { content: ""; position: absolute;' +
        ' inset: -2px; border: 2px solid #000 }</style>' +
        '<button type="button">Browser ring</button><button type="button" class="ring">Ring on ::after</button>' +
        '<a href="#x" style="outline: none; box-shadow: none">x</a>',
    );
    const { stops, problems } = await focusProblems(target);
    expect(stops).toBe(3);
    // The link draws nothing on focus.
    expect(problems).toEqual([{ element: '<a> "x"', problem: 'no visible focus indicator' }]);
  });

  test('finds focus hidden under a bar stuck to the bottom of the window', async ({ page: target }) => {
    await target.setViewportSize({ width: 800, height: 400 });
    await show(
      target,
      '<div style="height: 360px"></div><button type="button">Save</button>' +
        '<div style="position: fixed; bottom: 0; left: 0; right: 0; height: 120px; background: #eee"></div>',
    );
    const { problems } = await focusProblems(target);
    expect(problems).toEqual([{ element: '<button> "Save"', problem: 'focused but covered by something else' }]);
  });

  test('starts from the main content through the skip link', async ({ page: target }) => {
    await target.setContent(
      page(
        '<a href="#main">Skip to main content</a><nav><a href="#a">A</a><a href="#b">B</a></nav>' +
          '<main id="main" tabindex="-1"><button type="button">Save</button></main>',
      ),
    );
    const { stops, problems } = await focusProblems(target, { from: 'skip-link' });
    // The skip link, then Save: the navigation is skipped.
    expect(stops).toBe(2);
    expect(problems).toEqual([]);
  });

  test('refuses to start from the main content without a skip link', async ({ page: target }) => {
    await show(target, '<button type="button">Save</button>');
    await expect(focusProblems(target, { from: 'skip-link' })).rejects.toThrow(/Skip to main content/);
  });
});

test.describe('text that wraps', () => {
  // A badge in a column too narrow for its words, as "↑ H" was in the result sheet's 48 px Flag column.
  const chip = (style: string) =>
    `<span class="fui-Badge" style="display: inline-flex; font: 12px/16px sans-serif; ${style}">↑ H</span>`;

  test('finds a badge whose text falls onto a second line', async ({ page: target }) => {
    await show(target, `<div style="width: 14px">${chip('')}</div>`);
    expect(await wrappedBadges(target)).toEqual([{ text: '↑ H', lines: 2 }]);
  });

  test('leaves a badge that fits, and one that is told not to wrap, alone', async ({ page: target }) => {
    await show(target, `<div style="width: 14px">${chip('white-space: nowrap')}</div><div>${chip('')}</div>`);
    expect(await wrappedBadges(target)).toEqual([]);
  });

  test('does not count the words only a screen reader gets', async ({ page: target }) => {
    await show(
      target,
      '<span class="fui-Badge" style="display: inline-flex; font: 12px/16px sans-serif; white-space: nowrap">' +
        '<span aria-hidden="true">↑ H</span>' +
        '<span style="position: absolute; width: 1px; height: 1px; overflow: hidden; clip: rect(0 0 0 0)">High, above the range</span>' +
        '</span>',
    );
    expect(await wrappedBadges(target)).toEqual([]);
  });

  test('finds any element by its selector', async ({ page: target }) => {
    await show(target, '<p class="time" style="width: 40px; font: 12px/16px sans-serif">9:00 am – 1:00 pm</p>');
    const [time] = await wrappedText(target, '.time');
    expect(time?.text).toBe('9:00 am – 1:00 pm');
    expect(time?.lines).toBeGreaterThan(1);
  });
});

test.describe('text that is cut off', () => {
  // A status badge in a column too narrow for it, as "Awaiting approval" was on Purchase orders at a 1024 px window.
  const badge = (content: string, style = '') =>
    `<span class="fui-Badge" style="display: inline-flex; font: 12px/16px sans-serif; white-space: nowrap; padding: 0 6px; ${style}">${content}</span>`;
  const box = (width: number, content: string, style = 'overflow: hidden') =>
    `<div style="width: ${width}px; ${style}">${content}</div>`;

  test('finds a badge whose words a narrow box cuts off', async ({ page: target }) => {
    await show(target, box(60, badge('Awaiting approval')));
    const [cut, ...others] = await clippedBadges(target);
    expect(others).toEqual([]);
    expect(cut?.text).toBe('Awaiting approval');
    expect(cut?.hidden).toBeGreaterThan(20);
  });

  test('counts a badge that ends its words in an ellipsis as cut off', async ({ page: target }) => {
    const shortened = badge(
      '<span style="overflow: hidden; text-overflow: ellipsis">Awaiting approval</span>',
      'max-width: 100%; box-sizing: border-box',
    );
    await show(target, box(60, shortened));
    expect((await clippedBadges(target)).map((found) => found.text)).toEqual(['Awaiting approval']);
  });

  test('finds a badge out of view in a box that scrolls sideways', async ({ page: target }) => {
    await show(
      target,
      box(120, `<div style="width: 400px; padding-left: 300px">${badge('Approved')}</div>`, 'overflow-x: auto'),
    );
    expect((await clippedBadges(target)).map((found) => found.text)).toEqual(['Approved']);
  });

  test('leaves a badge that fits, and one in a box that lets it overflow, alone', async ({ page: target }) => {
    await show(target, box(200, badge('Awaiting approval')) + box(60, badge('Awaiting approval'), ''));
    expect(await clippedBadges(target)).toEqual([]);
  });

  test('does not count the words only a screen reader gets', async ({ page: target }) => {
    const flag = badge(
      '<span aria-hidden="true">↑ H</span>' +
        '<span style="position: absolute; width: 1px; height: 1px; overflow: hidden; clip: rect(0 0 0 0)">High, above the range</span>',
    );
    await show(target, box(60, flag));
    expect(await clippedBadges(target)).toEqual([]);
  });
});

test.describe('how a screen fits its window', () => {
  // The sweep of every staff screen at every window size (apps/staff/fit) relies on these: each kind of problem found,
  // and what a screen does on purpose (a wide table in a box that scrolls, a long note shortened in a cell) left alone.
  const kinds = async (target: Page) => (await fitProblems(target)).problems.map((problem) => problem.kind);
  const font = 'font: 14px/20px sans-serif';

  test('passes a page that fits', async ({ page: target }) => {
    await show(
      target,
      `<h1 style="${font}">Purchase orders</h1><label style="${font}">Vendor <input></label>` +
        `<button type="button">Save</button>`,
    );
    expect(await fitProblems(target)).toEqual({ problems: [], shortenedCells: 0 });
  });

  test('finds a page wider than the window, and the element that makes it so', async ({ page: target }) => {
    await target.setViewportSize({ width: 800, height: 600 });
    await show(target, `<div style="${font}"><section id="wide" style="width: 1200px">Bed board</section></div>`);
    const { problems } = await fitProblems(target);
    expect(problems.map((problem) => problem.kind)).toEqual(['page-scrolls-sideways']);
    expect(problems[0]?.where).toBe('section: Bed board');
    expect(problems[0]?.pixels).toBeGreaterThan(390);
  });

  test('leaves a wide table alone in a box that scrolls sideways', async ({ page: target }) => {
    await target.setViewportSize({ width: 800, height: 600 });
    await show(
      target,
      `<div style="overflow-x: auto; ${font}"><table style="width: 1400px"><tr><th>Patient</th><th>Doctor</th></tr></table></div>`,
    );
    expect(await fitProblems(target)).toEqual({ problems: [], shortenedCells: 0 });
  });

  test('leaves the headings of a wide table alone where it scrolls inside a card that hides its overflow', async ({
    page: target,
  }) => {
    await target.setViewportSize({ width: 800, height: 600 });
    await show(
      target,
      `<div style="overflow: hidden; width: 600px; ${font}"><div style="overflow-x: auto">` +
        `<table style="width: 1400px; table-layout: fixed"><tr><th>Patient</th><th style="width: 1200px">Doctor</th>` +
        `<th>Status</th></tr></table></div></div>`,
    );
    expect(await fitProblems(target)).toEqual({ problems: [], shortenedCells: 0 });
  });

  test('leaves a skip link and a count badge on its button alone', async ({ page: target }) => {
    await show(
      target,
      `<div style="overflow: hidden; ${font}"><a href="#main" style="position: absolute; left: -9999px">Skip to main content</a>` +
        `<span style="position: relative; display: inline-block"><button type="button" aria-label="Notifications" style="width: 32px; height: 32px"></button>` +
        `<span class="fui-CounterBadge" style="position: absolute; top: 2px; right: 2px; ${font}">2</span></span></div>`,
    );
    expect(await fitProblems(target)).toEqual({ problems: [], shortenedCells: 0 });
  });

  test('leaves a Save bar that stays in place over the form scrolling under it alone', async ({ page: target }) => {
    await target.setViewportSize({ width: 800, height: 300 });
    await show(
      target,
      `<main style="height: 300px; overflow-y: auto; ${font}"><label style="display: block; height: 260px">Address</label>` +
        `<label style="display: block">Pin code <input></label>` +
        `<div style="position: sticky; bottom: 0; background: white"><button type="button">Save</button></div></main>`,
    );
    expect((await fitProblems(target)).problems.filter((problem) => problem.kind === 'overlap')).toEqual([]);
  });

  test('counts a note clamped to two lines in a cell as shortened, not cut off', async ({ page: target }) => {
    const clamp = 'display: -webkit-box; -webkit-line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden';
    await show(
      target,
      `<table style="width: 300px; table-layout: fixed; ${font}"><tr><td><span style="${clamp}">` +
        'Chamber corrosion; failed the pressure vessel test at the annual inspection and again on the retest' +
        '</span></td></tr></table>',
    );
    const report = await fitProblems(target);
    expect(report.problems).toEqual([]);
  });

  test('finds headings drawn over each other', async ({ page: target }) => {
    // Three columns at the same place, as Patient, Alleged cause and Police station were on the MLC register.
    const heading = (text: string) => `<span style="position: absolute; left: 10px; top: 0; ${font}">${text}</span>`;
    await show(
      target,
      `<div style="position: relative; height: 40px">${heading('Patient')}${heading('Police station')}</div>`,
    );
    const { problems } = await fitProblems(target);
    expect(problems).toHaveLength(1);
    expect(problems[0]).toMatchObject({ kind: 'overlap', where: 'span: Patient', other: 'span: Police station' });
  });

  test('finds a label drawn over a field', async ({ page: target }) => {
    await show(
      target,
      `<div style="position: relative; ${font}"><input aria-label="Quantity" style="width: 200px">` +
        `<span style="position: absolute; left: 20px; top: 2px">Items</span></div>`,
    );
    expect(await kinds(target)).toEqual(['overlap']);
  });

  test('leaves text inside its own button, and a field inside its own wrapper, alone', async ({ page: target }) => {
    await show(
      target,
      `<button type="button" style="${font}"><span>Approve order</span></button>` +
        `<span class="fui-Input"><span style="${font}">₹</span><input aria-label="Rate"></span>`,
    );
    expect(await kinds(target)).toEqual([]);
  });

  test('finds text cut off without an ellipsis', async ({ page: target }) => {
    await show(
      target,
      `<div style="width: 60px; overflow: hidden; white-space: nowrap; ${font}">Awaiting approval</div>`,
    );
    const { problems } = await fitProblems(target);
    expect(problems.map((problem) => problem.kind)).toEqual(['cut-off']);
    expect(problems[0]?.pixels).toBeGreaterThan(20);
  });

  test('finds a column heading shortened to an ellipsis', async ({ page: target }) => {
    const cell = 'width: 60px; overflow: hidden; white-space: nowrap; text-overflow: ellipsis';
    await show(
      target,
      `<table style="table-layout: fixed; width: 120px; ${font}"><tr><th style="${cell}">Police station</th>` +
        `<th style="${cell}">No.</th></tr></table>`,
    );
    expect(await kinds(target)).toEqual(['shortened']);
  });

  test("counts a long note shortened in a table's cell, without failing it", async ({ page: target }) => {
    const cell = 'width: 60px; overflow: hidden; white-space: nowrap; text-overflow: ellipsis';
    await show(
      target,
      `<table style="table-layout: fixed; width: 120px; ${font}"><tr><td style="${cell}">Fever for three days</td>` +
        `<td style="${cell}">Ward</td></tr></table>`,
    );
    expect(await fitProblems(target)).toEqual({ problems: [], shortenedCells: 1 });
  });

  test('does not count text out of view in a box that scrolls', async ({ page: target }) => {
    await show(
      target,
      `<div style="width: 120px; overflow-x: auto; ${font}"><div style="width: 400px">Out of view at the end</div></div>`,
    );
    expect(await kinds(target)).toEqual([]);
  });

  test('finds a badge that wraps, and leaves the words only a screen reader gets alone', async ({ page: target }) => {
    await show(
      target,
      `<div style="width: 50px"><span class="fui-Badge" style="display: inline-flex; ${font}">Awaiting approval</span></div>` +
        '<span style="position: absolute; width: 1px; height: 1px; overflow: hidden; clip: rect(0 0 0 0)">Hidden words over the badge</span>',
    );
    expect(await kinds(target)).toEqual(['badge-wraps']);
  });
});
