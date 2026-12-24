import { type Page, expect, test } from '@playwright/test';

const as = (page: Page, user: string, url: string) => page.context().addCookies([{ name: 'mock-user', value: user, url }]);
const title = (page: Page) => page.getByRole('heading', { level: 1 });

async function askForCode(page: Page, email: string): Promise<void> {
  await page.getByLabel('E-Mail-Adresse').fill(email);
  await page.getByRole('button', { name: 'Code schicken' }).click();
}

async function signInWithCode(page: Page, email: string): Promise<void> {
  await askForCode(page, email);
  await expect(title(page)).toHaveText('Code eingeben');
  await expect(page.locator('.code input').first()).toBeFocused();
  await page.keyboard.type('123456');
}

/** A device that has a passkey ready and needs no finger. */
async function addDevice(page: Page): Promise<void> {
  const devtools = await page.context().newCDPSession(page);
  await devtools.send('WebAuthn.enable');
  await devtools.send('WebAuthn.addVirtualAuthenticator', {
    options: { protocol: 'ctap2', transport: 'internal', hasResidentKey: true, hasUserVerification: true, isUserVerified: true },
  });
}

test.beforeEach(async ({ page, baseURL }) => {
  await as(page, 'nobody', baseURL!);
});

test('a code by e-mail signs in at the page somebody wanted to see', async ({ page }) => {
  await page.goto('/sources');
  await expect(title(page)).toHaveText('Gute Aussichten');
  await expect(page).toHaveTitle('Anmelden · Wetterdaten');
  await page.getByRole('button', { name: 'Code schicken' }).click();
  await expect(page.getByText('Bitte eine E-Mail-Adresse eingeben.')).toBeAttached();
  await askForCode(page, 'editor@example.org');
  await expect(page.getByText('Wenn editor@example.org ein Konto hat')).toBeVisible();
  await expect(page.locator('.code input').first()).toBeFocused();
  await page.keyboard.type('654321');
  await expect(page.getByRole('alert')).toContainText('Dieser Code stimmt nicht oder gilt nicht mehr.');
  await expect(page.locator('.code input').first()).toBeFocused();
  await expect(page.locator('.code input').first()).toHaveValue('');
  await page.keyboard.type('123456');
  await expect(title(page)).toHaveText('Nächstes Mal ohne Code');
  await page.getByRole('button', { name: 'Später' }).click();
  await expect(page).toHaveURL('/sources');
  await expect(title(page)).toHaveText('Alle Werte haben eine Herkunft');
});

test('nobody is asked about a passkey twice', async ({ page, baseURL }) => {
  await page.goto('/');
  await signInWithCode(page, 'reader@example.org');
  await page.getByRole('button', { name: 'Später' }).click();
  await expect(page.getByRole('button', { name: 'Einstellungen' })).toBeVisible();
  await as(page, 'nobody', baseURL!);
  await page.reload();
  await signInWithCode(page, 'reader@example.org');
  await expect(page.getByRole('button', { name: 'Einstellungen' })).toBeVisible();
});

test('a new code can be asked for after two minutes', async ({ page }) => {
  await page.clock.install();
  await page.goto('/');
  await askForCode(page, 'reader@example.org');
  const again = page.getByRole('button', { name: 'Neuen Code schicken' });
  await expect(again).toBeDisabled();
  await page.clock.fastForward('02:00');
  await again.click();
  await expect(page.getByText('Ein neuer Code ist unterwegs.')).toBeVisible();
  await expect(again).toBeDisabled();
  await expect(page.locator('.code input').first()).toBeFocused();
});

test('a passkey set up after a code signs in the next time', async ({ page }) => {
  await addDevice(page);
  await page.goto('/');
  await signInWithCode(page, 'editor@example.org');
  await page.getByRole('button', { name: 'Passkey einrichten' }).click();
  await page.getByRole('button', { name: 'Einstellungen' }).click();
  await page.getByRole('button', { name: 'Abmelden' }).click();
  await expect(title(page)).toHaveText('Gute Aussichten');
  // The passkey comes first now.
  await expect(page.getByRole('main').getByRole('button').first()).toHaveText('Mit Passkey anmelden');
  await page.getByRole('button', { name: 'Mit Passkey anmelden' }).click();
  await page.getByRole('button', { name: 'Einstellungen' }).click();
  await expect(page.getByText('Mira Hofer')).toBeVisible();
});

test('the settings set up a passkey', async ({ page, baseURL }) => {
  await as(page, 'reader', baseURL!);
  await addDevice(page);
  await page.goto('/');
  await page.getByRole('button', { name: 'Einstellungen' }).click();
  await page.getByRole('button', { name: 'Passkey einrichten' }).click();
  await expect(page.getByText('Passkey eingerichtet')).toBeVisible();
});

test('whoever closes the question for the passkey can go on', async ({ page }) => {
  await page.addInitScript(() => {
    navigator.credentials.get = () => Promise.reject(new DOMException('', 'NotAllowedError'));
  });
  await page.goto('/');
  await page.getByRole('button', { name: 'Mit Passkey anmelden' }).click();
  await expect(page.getByRole('alert')).toContainText('Es wurde kein Passkey verwendet.');
  await askForCode(page, 'reader@example.org');
  await expect(title(page)).toHaveText('Code eingeben');
});

test('the page says when it goes on, and where a second factor is asked for', async ({ page }) => {
  await page.goto('/search?month=7');
  await askForCode(page, 'often@example.org');
  await expect(page.getByRole('alert')).toContainText('In 12 Minuten geht es wieder.');
  await signInWithCode(page, 'careful@example.org');
  await expect(page.getByRole('alert')).toContainText('Dieses Konto braucht einen zweiten Faktor.');
  await expect(page.getByRole('link', { name: 'Dort anmelden' })).toHaveAttribute('href', '/auth/sign-in?returnUrl=%2Fsearch%3Fmonth%3D7');
});

test('a browser that keeps no cookie hears of it', async ({ page }) => {
  await page.route('**/auth/code/redeem', (route) => route.fulfill({ status: 204 }));
  await page.goto('/');
  await signInWithCode(page, 'reader@example.org');
  await expect(page.getByRole('alert')).toContainText('Der Browser hat die Anmeldung nicht behalten.');
});

test('without a page of its own the app leads to the provider', async ({ page }) => {
  await page.route('**/auth/options', (route) => route.fulfill({ json: { ownPage: false } }));
  await page.route('**/auth/sign-in?*', (route) => route.fulfill({ contentType: 'text/html', body: '<h1>Provider</h1>' }));
  await page.goto('/sources');
  await expect(page.getByText('Anmeldung nötig')).toBeVisible();
  await page.getByRole('button', { name: 'Anmelden' }).click();
  await expect(page).toHaveURL('/auth/sign-in?returnUrl=%2Fsources');
});

const SEETAL = '/?lat=47.2&lon=12.1&elevation=600&name=Seetal';
const dialog = (page: Page) => page.locator('.coar-dialog');

test('a page that was asked for after the session ended is there after signing in', async ({ page, baseURL }) => {
  await as(page, 'editor', baseURL!);
  await page.goto('/sources');
  await expect(title(page)).toHaveText('Alle Werte haben eine Herkunft');
  await as(page, 'nobody', baseURL!);
  await page.getByRole('link', { name: 'Pflege' }).first().click();
  await expect(title(page).filter({ visible: true })).toHaveText('Die Sitzung ist abgelaufen');
  await signInWithCode(page, 'editor@example.org');
  await page.getByRole('button', { name: 'Später' }).click();
  await expect(page).toHaveURL('/entries');
  await expect(page.getByRole('main').getByRole('listitem').first()).toBeVisible();
  await expect(page.getByText('Das hat nicht geklappt')).toHaveCount(0);
});

test('an open dialog makes way for the sign-in page', async ({ page, baseURL }) => {
  await as(page, 'editor', baseURL!);
  await page.goto(SEETAL);
  await page.getByRole('button', { name: /^Höchsttemperatur/ }).first().click();
  await expect(dialog(page)).toBeVisible();
  await dialog(page).getByRole('button', { name: 'Ändern' }).click();
  await dialog(page).getByLabel('Neuer Wert').fill('12');
  await dialog(page).getByLabel('Woher hast du ihn?').fill('Eigene Messung');
  await dialog(page).getByLabel('Warum änderst du ihn?').fill('Genauer.');
  await as(page, 'nobody', baseURL!);
  await dialog(page).getByRole('button', { name: 'Eintragen' }).click();
  await expect(title(page).filter({ visible: true })).toHaveText('Die Sitzung ist abgelaufen');
  await expect(dialog(page)).toHaveCount(0);
  await page.getByLabel('E-Mail-Adresse').focus();
  await page.keyboard.press('Tab');
  await expect(page.getByRole('button', { name: 'Code schicken' })).toBeFocused();
  // The value that waited is entered now.
  await signInWithCode(page, 'editor@example.org');
  await page.getByRole('button', { name: 'Später' }).click();
  await expect(title(page)).toHaveText('Seetal');
  await page.goto('/entries');
  await expect(page.getByText('Genauer.').first()).toBeVisible();
});

/** The page says what this person may do, so that a page that loads again is not taken for the one of somebody else. */
const reads = (page: Page) => page.getByText('zeigt, woher er kommt.');
const edits = (page: Page) => page.getByText('zeigt, woher er kommt, und lässt dich ihn ändern.');

test('somebody else does not find what the person before had open', async ({ page, baseURL }) => {
  await as(page, 'editor', baseURL!);
  await page.goto(SEETAL);
  await expect(edits(page)).toBeVisible();
  await as(page, 'nobody', baseURL!);
  await page.getByRole('button', { name: /^Höchsttemperatur/ }).first().click();
  await signInWithCode(page, 'reader@example.org');
  await page.getByRole('button', { name: 'Später' }).click();
  await expect(reads(page)).toBeVisible();
  await expect(edits(page)).toHaveCount(0);
  await expect(dialog(page)).toHaveCount(0);
});

test('a tab hears who signs in in another one', async ({ page, context, baseURL }) => {
  await as(page, 'editor', baseURL!);
  await page.goto(SEETAL);
  await expect(edits(page)).toBeVisible();
  await as(page, 'nobody', baseURL!);
  const other = await context.newPage();
  await other.goto('/');
  await signInWithCode(other, 'reader@example.org');
  await expect(reads(page)).toBeVisible();
  await expect(edits(page)).toHaveCount(0);

  // The passkey was offered to the one before.
  await expect(other.getByRole('button', { name: 'Später' })).toBeVisible();
  await as(page, 'editor', baseURL!);
  await page.reload();
  await expect(edits(page)).toBeVisible();
  await expect(other.getByRole('button', { name: 'Später' })).toHaveCount(0);
  await expect(other.getByRole('button', { name: 'Einstellungen' })).toBeVisible();
});

test('signing in again in one tab lets the others go on', async ({ page, context, baseURL }) => {
  await as(page, 'editor', baseURL!);
  await page.goto('/sources');
  await expect(title(page)).toHaveText('Alle Werte haben eine Herkunft');
  await as(page, 'nobody', baseURL!);
  await page.getByRole('link', { name: 'Pflege' }).first().click();
  await expect(title(page).filter({ visible: true })).toHaveText('Die Sitzung ist abgelaufen');
  const other = await context.newPage();
  await other.goto('/');
  await signInWithCode(other, 'editor@example.org');
  await expect(page).toHaveURL('/entries');
  await expect(page.getByRole('main').getByRole('listitem').first()).toBeVisible();
});
