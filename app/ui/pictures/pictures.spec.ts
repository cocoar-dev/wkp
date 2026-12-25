import { mkdirSync, writeFileSync } from 'node:fs';
import { type Locator, type Page, test } from '@playwright/test';
import { MOMENT } from '../pictures.config';

// The pictures of the documentation, in the light and in the dark appearance, from the sample data and at a fixed time,
// so that only a picture that looks different changes its file. `-g "home|settings"` takes some of them.
// PICTURES_OUT names another folder, to look at them first.

const OUT = process.env.PICTURES_OUT ?? `${import.meta.dirname}/../../../docs/img`;

interface Scene {
  path: string;
  /** Who is signed in. Without it somebody who may do everything. */
  user?: string;
  phone?: boolean;
  /** For a part that is higher than the screen. */
  tall?: boolean;
  /** What happens before the picture is taken. */
  steps?: (page: Page) => Promise<void>;
  /** The part of the page to show. Without it, what fits on the screen. */
  part?: (page: Page) => Locator;
}

const EICHBERG = '/?lat=47.5&lon=13.4&elevation=500&name=Eichberg';
const FEBRUARY = `/history${EICHBERG.slice(1)}&from=02-01&until=02-29`;
const panel = (heading: string) => (page: Page) => page.locator('section.panel', { has: page.getByRole('heading', { name: heading }) });
const dialog = (page: Page) => page.locator('.coar-dialog');

/** One entry for each view that a page of the documentation explains. */
const scenes: Record<string, Scene> = {
  look: { path: EICHBERG },
  'look-phone': { path: EICHBERG, phone: true },
  year: { path: EICHBERG, tall: true, part: panel('The typical year') },
  origins: { path: EICHBERG, tall: true, part: panel('Where the values are from') },
  history: { path: FEBRUARY },
  'history-years': { path: FEBRUARY, tall: true, part: panel('Year by year') },
  'history-days': {
    path: `/history${EICHBERG.slice(1)}&from=12-20&until=12-31`,
    tall: true,
    part: dialog,
    steps: (page) => page.getByRole('button', { name: '2021, show the single days' }).click(),
  },
  search: { path: '/search?month=7&lat=47.5&lon=13.4&name=Eichberg&radiusKm=600&minTemperatureMax=22' },
  value: {
    path: EICHBERG,
    tall: true,
    part: dialog,
    steps: async (page) => {
      await page.getByRole('button', { name: /^Maximum temperature in July/ }).click();
      await dialog(page).getByRole('button', { name: 'Change' }).click();
      await dialog(page).getByLabel('New value').fill('23.8');
      await dialog(page).getByLabel('Where is it from?').fill('Records of the municipality');
      await dialog(page).getByLabel('Why do you change it?').fill('The station moved last year.');
    },
  },
  entries: { path: '/entries' },
  sources: { path: '/sources' },
  delivery: { path: '/deliveries/12' },
  'sign-in': { path: '/', user: 'nobody' },
};

/** The page once it stands still: maps draw in steps, and pictures fade in. */
async function shot(page: Page, part: Locator | undefined): Promise<string> {
  const devtools = await page.context().newCDPSession(page);
  const box = await part?.boundingBox();
  const clip = box ? { x: box.x - 16, y: box.y - 16, width: box.width + 32, height: box.height + 32, scale: 1 } : undefined;
  let before = '';
  for (let i = 0; i < 40; i++) {
    // The browser refuses while it has nothing drawn yet.
    const now = await devtools.send('Page.captureScreenshot', { format: 'webp', quality: 85, clip }).then((shown) => shown.data, () => '');
    if (now && now === before) return now;
    before = now;
    await page.waitForTimeout(250);
  }
  throw new Error('The page does not stand still.');
}

for (const [name, { path, user, phone, tall, steps, part }] of Object.entries(scenes)) {
  for (const colorScheme of ['light', 'dark'] as const) {
    test.describe(colorScheme, () => {
      test.use({ colorScheme, viewport: phone ? { width: 390, height: 844 } : { width: 1344, height: tall ? 2400 : 840 }, deviceScaleFactor: phone ? 2 : 1.25, hasTouch: phone });
      test(name, async ({ page, baseURL }) => {
        if (user) await page.context().addCookies([{ name: 'mock-user', value: user, url: baseURL! }]);
        await page.clock.setFixedTime(MOMENT);
        await page.goto(path);
        await page.waitForLoadState('networkidle');
        await steps?.(page);
        // The cursor of a text field blinks.
        await page.addStyleTag({ content: '* { caret-color: transparent !important }' });
        const target = part?.(page);
        // In the middle, where no bar at the top or at the bottom covers it.
        await target?.evaluate((element) => element.scrollIntoView({ block: 'center' }));
        const picture = await shot(page, target);
        mkdirSync(OUT, { recursive: true });
        writeFileSync(`${OUT}/${name}-${colorScheme}.webp`, picture, 'base64');
      });
    });
  }
}
