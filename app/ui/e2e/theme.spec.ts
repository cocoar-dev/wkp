import { readFileSync } from 'node:fs';
import { expect, test } from '@playwright/test';

const surfaces = ['neutral-primary', 'neutral-secondary', 'neutral-tertiary', 'accent-tertiary'].map((name) => `--coar-background-${name}`);
const readable = [
  ...['neutral-primary', 'neutral-secondary', 'neutral-tertiary', 'accent-primary'].map((name) => `--coar-text-${name}`),
  ...['success', 'warning', 'error'].map((name) => `--coar-text-semantic-${name}-bold`),
  '--coar-text-placeholder',
];

test('the styles are what the Theme Editor writes for the kept theme', async ({ page }) => {
  await page.goto('/');
  const css = await page.evaluate(async () => {
    const { openThemeEditor, themeFiles } = await import(/* @vite-ignore */ `${location.origin}/src/theme-editor.ts`);
    await openThemeEditor();
    return themeFiles().css;
  });
  // After an update of the library or a change by hand: `pnpm theme`, and change something there.
  expect(css === readFileSync('src/coar-theme--wkp.css', 'utf8'), 'src/coar-theme--wkp.css belongs to src/theme.json').toBe(true);
});

for (const colorScheme of ['light', 'dark'] as const) {
  test(`the colours can be told apart, ${colorScheme}`, async ({ page }) => {
    await page.emulateMedia({ colorScheme });
    await page.goto('/');
    await expect(page.getByRole('navigation')).toBeVisible();
    const pairs = [
      ...surfaces.flatMap((on) => readable.map((color) => ({ color, on, least: 4.5 }))),
      ...['primary', 'hover', 'active'].map((name) => ({ color: '--coar-text-on-accent', on: `--coar-background-accent-${name}`, least: 4.5 })),
      ...surfaces.flatMap((on) => ['--coar-focus-color', '--coar-border-input'].map((color) => ({ color, on, least: 3 }))),
      { color: '--chart-ink', on: '--chart-paper', least: 4.5 },
      ...['--chart-ink', '--chart-text'].map((color) => ({ color, on: '--chart-land', least: 4.5 })),
      // The bars stand for numbers, and those by hand have the accent.
      ...['warm', 'rain', 'sun'].map((name) => ({ color: `--wx-${name}`, on: '--coar-background-neutral-primary', least: 3 })),
      ...['--wx-warm', '--wx-rain', '--wx-sun'].map((color) => ({ color, on: '--typical', least: 3 })),
      ...['neutral-primary', 'neutral-secondary', 'accent-primary'].map((name) => ({ color: `--coar-text-${name}`, on: '--typical', least: 4.5 })),
      ...['primary', 'secondary', 'accent-primary'].map((name) => ({ color: `--coar-text-${name === 'accent-primary' ? name : `neutral-${name}`}`, on: '--canvas', least: 4.5 })),
    ];
    const weak = await page.evaluate((pairs) => {
      const pen = document.createElement('canvas').getContext('2d', { willReadFrequently: true })!;
      const probe = document.body.appendChild(document.createElement('i'));
      const luminance = (color: string) => {
        probe.style.color = color.startsWith('--') ? `var(${color})` : color;
        pen.fillStyle = getComputedStyle(probe).color;
        pen.fillRect(0, 0, 1, 1);
        const [r, g, b] = [...pen.getImageData(0, 0, 1, 1).data].map((value) => (value / 255 <= 0.04045 ? value / 255 / 12.92 : ((value / 255 + 0.055) / 1.055) ** 2.4));
        return 0.2126 * r! + 0.7152 * g! + 0.0722 * b!;
      };
      return pairs.flatMap(({ color, on, least }) => {
        const [dark, light] = [luminance(color), luminance(on)].sort((a, b) => a - b);
        const contrast = (light! + 0.05) / (dark! + 0.05);
        return contrast < least ? [`${color} on ${on}: ${contrast.toFixed(2)}, not ${least}`] : [];
      });
    }, pairs);
    expect(weak).toEqual([]);
  });
}
