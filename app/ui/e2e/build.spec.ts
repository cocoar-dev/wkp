import { execFileSync } from 'node:child_process';
import { readFileSync, readdirSync, rmSync } from 'node:fs';
import { expect, test } from '@playwright/test';

test('the built styles keep the colours of both schemes', async ({ page }, info) => {
  const out = info.outputPath('dist');
  execFileSync('pnpm', ['exec', 'vite', 'build', '--outDir', out, '--logLevel', 'error']);
  const css = readdirSync(`${out}/assets`).filter((f) => f.endsWith('.css')).map((f) => readFileSync(`${out}/assets/${f}`, 'utf8')).join('\n');
  rmSync(out, { recursive: true });
  const background = (scheme: string) =>
    page.evaluate((name) => {
      document.documentElement.className = `coar-theme--wkp ${name}`;
      const box = document.body.appendChild(document.createElement('div'));
      box.style.background = 'var(--coar-background-neutral-primary)';
      return getComputedStyle(box).backgroundColor;
    }, scheme);
  await page.setContent(`<!doctype html><style>${css.replaceAll('</style', '')}</style>`);
  const [light, dark] = [await background('light-mode'), await background('dark-mode')];
  expect(light).not.toBe('rgba(0, 0, 0, 0)');
  expect(dark).not.toBe('rgba(0, 0, 0, 0)');
  expect(dark).not.toBe(light);
});
