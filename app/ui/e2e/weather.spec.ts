import { type Page, expect, test } from '@playwright/test';

const EICHBERG = '/?lat=47.5&lon=13.4&elevation=500&name=Eichberg';
const SEETAL = '/?lat=47.2&lon=12.1&elevation=600&name=Seetal';
const as = (page: Page, user: 'reader' | 'editor') => page.context().addCookies([{ name: 'mock-user', value: user, url: 'http://localhost:5196' }]);
const region = (page: Page, name: string) => page.getByRole('region', { name });
const cell = (page: Page, name: string) => page.getByRole('button', { name: new RegExp(`^${name}`) });
const dialog = (page: Page) => page.locator('.coar-dialog');

test('a place is found by its name, and the next visit goes on there', async ({ page }) => {
  await page.goto('/');
  await expect(page.getByRole('heading', { name: 'Wie ist das Wetter dort?' })).toBeVisible();
  const field = page.getByRole('combobox', { name: 'Ort' });
  await field.fill('seet');
  await expect(page.getByRole('option')).toHaveCount(1);
  await expect(field).toHaveAttribute('aria-expanded', 'true');
  await field.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: 'Seetal' })).toBeVisible();
  await expect(page).toHaveURL(/lat=47\.2&lon=12\.1&name=Seetal/);
  await expect(region(page, 'Vorhersage').getByRole('listitem')).toHaveCount(10);
  await page.goto('/');
  await expect(page.getByRole('heading', { level: 1, name: 'Seetal' })).toBeVisible();
});

test('coordinates with an elevation are a place too', async ({ page }) => {
  await page.goto('/');
  await page.getByRole('combobox', { name: 'Ort' }).fill('47,51 13,42 510 m');
  await page.getByRole('option').click();
  await expect(page.getByRole('heading', { level: 1, name: '47,51° N, 13,42° O' })).toBeVisible();
  await expect(page.getByText('510 m', { exact: true })).toBeVisible();
});

test('an elevation can be added, and the note about it goes', async ({ page }) => {
  await page.goto('/?lat=47.5&lon=13.4&name=Eichberg');
  const note = page.getByText('Ohne Höhe in der Frage');
  await expect(note).toBeVisible();
  await page.getByRole('button', { name: 'Höhe eintragen' }).click();
  await page.getByRole('textbox', { name: 'Höhe' }).or(page.getByRole('spinbutton', { name: 'Höhe' })).fill('500');
  await page.getByRole('button', { name: 'Übernehmen' }).click();
  await expect(page).toHaveURL(/elevation=500/);
  await expect(note).toHaveCount(0);
});

test('every value says where it is from', async ({ page }) => {
  await as(page, 'reader');
  await page.goto(EICHBERG);
  await expect(page.getByText('Eichberg Flugplatz', { exact: true })).toBeVisible();
  await cell(page, 'Höchsttemperatur im Juli').click();
  await expect(dialog(page)).toContainText('Gemessen');
  await expect(dialog(page)).toContainText('GHCN-Daily, 4,4 km entfernt, 20 m höher');
  await expect(dialog(page).getByRole('button', { name: 'Ändern' })).toHaveCount(0);
  await page.keyboard.press('Escape');
  await cell(page, 'Regentage im Juli').click();
  await expect(dialog(page)).toContainText('The station is right.');
  await expect(dialog(page)).not.toContainText('Mira Hofer');
});

test('an amount of rain that nobody knows is not the same as none', async ({ page }) => {
  let rain: (number | undefined)[] = [];
  let probability: number[] = [];
  await page.route('**/api/v1/weather?*', async (route) => {
    const answer = await (await route.fetch()).json();
    for (const [i, day] of answer.forecast.days.entries()) {
      delete day.rainAmount;
      if (rain[i] !== undefined) day.rainAmount = rain[i];
      day.rainProbability = probability[i] ?? 0;
    }
    await route.fulfill({ json: answer });
  });
  const amounts = region(page, 'Vorhersage').locator('.amount');
  rain = [0, undefined, 2.5, ...Array<number>(7).fill(0)];
  await page.goto(EICHBERG);
  await expect(amounts).toHaveText(['', '–', '2,5 mm', ...Array<string>(7).fill('')]);
  rain = Array<number>(10).fill(0);
  await page.reload();
  await expect(region(page, 'Vorhersage').getByRole('listitem')).toHaveCount(10);
  await expect(amounts).toHaveCount(0);
  probability = [0.09, 0.1, 0.71];
  await page.reload();
  await expect(amounts).toHaveText(['', '0 mm', '0 mm', ...Array<string>(7).fill('')]);
  rain = [];
  await page.reload();
  await expect(amounts).toHaveText(Array<string>(10).fill('–'));
});

test('a period in the past or with an end before its start gets no answer', async ({ page }) => {
  await page.goto(`${EICHBERG}&from=2020-01-01&until=2020-01-05`);
  await expect(page.getByText('Der Zeitraum liegt in der Vergangenheit.')).toBeVisible();
  const past = page.getByRole('link', { name: 'Wie war es an diesen Tagen in den letzten Jahren?' });
  await expect(past).toHaveAttribute('href', /from=01-01&until=01-05$/);
  await page.goto(`${EICHBERG}&from=2090-01-05&until=2090-01-01`);
  await expect(page.getByText('Der letzte Tag liegt vor dem ersten.')).toBeVisible();
  await expect(past).toHaveCount(0);
  await expect(region(page, 'Vorhersage')).toHaveCount(0);
});

test('the last years stand below each other, with their single days', async ({ page }) => {
  await page.goto(`/history${EICHBERG.slice(1)}&from=02-01&until=02-29`);
  await expect(page.getByRole('heading', { level: 1, name: 'Februar in Eichberg' })).toBeVisible();
  const table = page.getByRole('table', { name: /^Februar in den Jahren/ });
  const last = new Date().getFullYear() - 1;
  await expect(table.getByRole('row', { name: new RegExp(`^${last},`) })).toBeVisible();
  await expect(table.getByRole('row').last()).toContainText('Durchschnitt');
  await expect(page.getByText(/^Gemessen in den Jahren \d+ bis \d+\. Ältere Werte gibt es hier nicht\.$/)).toBeVisible();
  await expect(page.getByText('Eichberg', { exact: true }).last()).toBeVisible();
  await expect(page.getByText(/GHCN-Daily, single days, 4,4 km entfernt, 20 m höher/).first()).toBeVisible();
  // A year without enough days with rain says so and shows no sum.
  await expect(page.getByText(`In ${last - 6} fehlen Tage.`)).toBeVisible();

  await table.getByRole('button', { name: `${last}, einzelne Tage zeigen` }).click();
  await expect(dialog(page)).toContainText(`Februar ${last}, Eichberg`);
  await expect(dialog(page).getByRole('row')).toHaveCount(1 + new Date(last, 2, 0).getDate());
});

test('single days of the last years are asked for in the address, over the turn of the year too', async ({ page }) => {
  await page.goto(`/history${EICHBERG.slice(1)}&from=12-28&until=01-06`);
  const last = new Date().getFullYear() - 1;
  await page.getByRole('button', { name: `${last - 1}, einzelne Tage zeigen` }).click();
  await expect(dialog(page)).toContainText(`28. Dezember ${last - 1} bis 6. Januar ${last}`);
  await expect(dialog(page).getByRole('row')).toHaveCount(11);
  await page.keyboard.press('Escape');

  await page.goto(`/history${EICHBERG.slice(1)}&from=01-01&until=06-30`);
  await expect(page.getByText('Höchstens 92 Tage auf einmal.')).toBeVisible();
  await page.getByText('Ganzer Monat').click();
  await expect(page).toHaveURL(/from=01-01&until=01-31/);
  await expect(page.getByRole('heading', { level: 1, name: 'Januar in Eichberg' })).toBeVisible();
});

test('the days of the forecast lead to the same days in the last years', async ({ page }) => {
  await page.goto(EICHBERG);
  await page.getByRole('link', { name: 'Wie war es an diesen Tagen in den letzten Jahren?' }).click();
  await expect(page).toHaveURL(/\/history\?lat=47\.5&lon=13\.4&elevation=500&name=Eichberg&from=\d\d-\d\d&until=\d\d-\d\d$/);
  await expect(page.getByRole('heading', { level: 2, name: 'Jahr für Jahr' })).toBeVisible();
});

test('a value is entered, replaced knowingly and taken back', async ({ page }) => {
  await page.goto(EICHBERG);
  const may = cell(page, 'Höchsttemperatur im Mai');
  const before = await may.innerText();
  await may.click();
  await dialog(page).getByRole('button', { name: 'Ändern' }).click();
  await dialog(page).getByRole('button', { name: 'Eintragen' }).click();
  await expect(dialog(page)).toBeVisible();

  const enter = async (value: string) => {
    await dialog(page).getByLabel('Neuer Wert').fill(value);
    await dialog(page).getByLabel('Woher hast du ihn?').fill('Eigene Messung');
    await dialog(page).getByLabel('Warum änderst du ihn?').fill('Der alte Wert war falsch.');
    await dialog(page).getByRole('button', { name: 'Eintragen' }).click();
  };
  await enter('19,4');
  await expect(may).toHaveText('19,4°');
  await expect(page.getByText('3 Werte von Hand')).toBeVisible();

  await may.click();
  await expect(dialog(page)).toContainText('Mira Hofer');
  await expect(dialog(page)).toContainText(`Der Import sagt ${before}.`);
  await dialog(page).getByRole('button', { name: 'Ändern' }).click();
  await enter('20,1');
  await expect(may).toHaveText('20,1°');

  await may.click();
  await dialog(page).getByRole('button', { name: 'Zurückziehen' }).click();
  await expect(may).toHaveText(before);
});

test('somebody who enters a value where another one holds learns of it first', async ({ page }) => {
  await page.goto(EICHBERG);
  const june = cell(page, 'Tiefsttemperatur im Juni');
  await june.click();
  await dialog(page).getByRole('button', { name: 'Ändern' }).click();
  await dialog(page).getByLabel('Neuer Wert').fill('12');
  await dialog(page).getByLabel('Woher hast du ihn?').fill('Eigene Messung');
  await dialog(page).getByLabel('Warum änderst du ihn?').fill('Genauer.');
  // Meanwhile, in another window.
  await page.evaluate(() =>
    fetch('/api/v1/entries', {
      method: 'POST',
      headers: { 'X-WKP-Request': '1' },
      body: JSON.stringify({ field: 'temperatureMin', month: 6, value: 11, station: { source: 'ghcn-daily', id: 'S-EICH' }, reason: 'War schneller.', origin: 'Messung' }),
    }),
  );
  await dialog(page).getByRole('button', { name: 'Eintragen' }).click();
  await expect(dialog(page)).toContainText('Dort gilt schon ein Eintrag');
  await expect(dialog(page)).toContainText('War schneller.');
  await dialog(page).getByRole('button', { name: 'Ersetzen' }).click();
  await expect(june).toHaveText('12,0°');
});

test('a value for a day expires with it', async ({ page }) => {
  await page.goto(EICHBERG);
  const last = region(page, 'Vorhersage').getByRole('listitem').last();
  await last.getByRole('button').click();
  await dialog(page).getByRole('combobox', { name: 'Wert' }).click();
  await page.getByRole('option', { name: 'Stärkste Böe' }).click();
  await expect(dialog(page)).toContainText('Keine Quelle kennt diesen Wert.');
  await expect(dialog(page)).toContainText('Der Eintrag läuft mit dem');
  await dialog(page).getByLabel('Neuer Wert').fill('54');
  await dialog(page).getByLabel('Woher hast du ihn?').fill('Warnung');
  await dialog(page).getByLabel('Warum trägst du ihn ein?').fill('Die Vorhersage kennt keine Böen.');
  await dialog(page).getByRole('button', { name: 'Eintragen' }).click();
  await expect(last).toContainText('54');
});

test('a new import that disagrees is reviewed', async ({ page }) => {
  await page.goto('/entries');
  const nav = page.getByRole('navigation', { name: 'Bereiche' });
  await expect(nav.getByRole('link', { name: /Pflege/ })).toContainText('1');
  const review = page.getByRole('article');
  await expect(review).toContainText('Seetal');
  await review.getByRole('button', { name: 'Import übernehmen' }).click();
  await expect(review).toHaveCount(0);
  await expect(nav.getByRole('link', { name: /Pflege/ })).toHaveText('Pflege');
  await page.getByText(/^Früher/).click();
  await expect(page.getByRole('listitem').filter({ hasText: 'Der neue Import stimmt.' })).toContainText('Regentage, Juli');
});

test('an entry is taken back from the list after a question', async ({ page }) => {
  await page.goto('/entries');
  const entry = page.getByRole('listitem').filter({ hasText: 'The nearest station is much higher up.' });
  await entry.getByRole('button', { name: /Zurückziehen/ }).click();
  await dialog(page).getByRole('button', { name: 'Abbrechen' }).click();
  await expect(entry).toBeVisible();
  await entry.getByRole('button', { name: /Zurückziehen/ }).click();
  await dialog(page).getByRole('button', { name: 'Zurückziehen' }).click();
  await expect(entry).toHaveCount(0);
});

test('the strip and the year say what is not known', async ({ page }) => {
  // Far away from every station.
  await page.goto('/?lat=0&lon=0&elevation=0&name=Null');
  await expect(page.getByText('Dafür gibt es noch keine Werte.')).toBeVisible();
  await expect(page.getByText('Nicht bekannt', { exact: true })).toBeVisible();
  await expect(cell(page, 'Regentage im Juli')).toHaveText('–');
  await page.goto(SEETAL);
  await expect(page.getByRole('heading', { level: 1, name: 'Seetal' })).toBeVisible();
});

test('the search keeps its question in the address', async ({ page }) => {
  await page.goto('/search?month=7&lat=47.5&lon=13.4&name=Eichberg&radiusKm=600&minTemperatureMax=22');
  const results = page.getByRole('list', { name: 'Treffer' });
  await expect(results.getByRole('listitem').first()).toContainText('Eichberg');
  await page.getByLabel('Höchsttemperatur ab').fill('28');
  await page.getByLabel('Höchsttemperatur ab').press('Tab');
  await expect(page).toHaveURL(/minTemperatureMax=28/);
  await expect(results.getByRole('listitem').first()).not.toContainText('Eichberg');
  await page.reload();
  await expect(page.getByLabel('Höchsttemperatur ab')).toHaveValue(/^28/);

  await page.getByLabel('Höchsttemperatur bis').fill('20');
  await page.getByLabel('Höchsttemperatur bis').press('Tab');
  await expect(page.getByText('Der erste Wert ist größer als der zweite.')).toBeVisible();
  await page.getByLabel('Höchsttemperatur ab').fill('19,9');
  await page.getByLabel('Höchsttemperatur ab').press('Tab');
  await page.getByLabel('Höchsttemperatur bis').fill('19,9');
  await page.getByLabel('Höchsttemperatur bis').press('Tab');
  await expect(page.getByText('So ist es hier nirgends üblich.')).toBeVisible();
  await page.getByRole('button', { name: 'Grenzen entfernen' }).click();
  await expect(results).toBeVisible();
});

test('stations without a wanted value are counted, and a result opens its year', async ({ page }) => {
  await page.goto('/search?month=7&minSunshineHours=6');
  await expect(page.getByRole('status').filter({ hasText: 'passen' })).toContainText('weiteren fehlt: Sonnenstunden am Tag.');
  await page.getByText('Auf der Karte zeigen').click();
  await expect(page.getByText('Wert fehlt', { exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'Ganzes Jahr ansehen' }).click();
  await expect(page).toHaveURL(/\/\?lat=/);
  await expect(page.getByRole('heading', { name: 'Das übliche Jahr' })).toBeVisible();
});

test('the way back from a result has the question again', async ({ page }) => {
  await page.goto('/search?month=2&maxRainDayShare=0.3&order=dry');
  await page.getByRole('button', { name: 'Ganzes Jahr ansehen' }).click();
  await expect(page.getByRole('heading', { name: 'Das übliche Jahr' })).toBeVisible();
  await page.goBack();
  await expect(page.getByLabel('Regentage bis')).toHaveValue('30');
  await expect(page.getByRole('combobox', { name: 'Monat' })).toContainText('Februar');
});

test('a delivery that was stopped is rejected with a reason', async ({ page }) => {
  await page.goto('/sources');
  await page.getByRole('article').filter({ hasText: 'Angehalten' }).getByRole('button', { name: 'Prüfen' }).click();
  await expect(page.getByRole('heading', { level: 2, name: 'Eichberg Flugplatz' })).toBeVisible();
  await page.getByRole('button', { name: 'Regenmenge auf der Karte zeigen' }).click();
  await expect(page.getByText(/^Regenmenge im Mittel/)).toBeVisible();
  await page.getByRole('button', { name: 'Lieferung ablehnen' }).click();
  await page.getByRole('button', { name: 'Ablehnen' }).click();
  await expect(page).toHaveURL(/deliveries/);
  await page.getByLabel('Warum lehnst du sie ab?').fill('Die Regentage fehlen.');
  await page.getByRole('button', { name: 'Ablehnen' }).click();
  await expect(page).toHaveURL(/\/sources$/);
  await expect(page.getByRole('listitem').filter({ hasText: 'Die Regentage fehlen.' })).toContainText('Mira Hofer');
  await page.goto('/deliveries/12');
  await expect(page.getByText('Diese Lieferung ist abgelehnt.')).toBeVisible();
});

test('what arrived is checked and then published', async ({ page }) => {
  await page.goto('/sources');
  const card = page.getByRole('article').filter({ hasText: 'GHCN-Daily' });
  await card.getByRole('button', { name: 'Prüfen lassen' }).click();
  await expect(card).toContainText('Unauffällig');
  await card.getByRole('button', { name: 'Freigeben' }).click();
  await dialog(page).getByRole('button', { name: 'Freigeben' }).click();
  await expect(card).toHaveCount(0);
  await expect(page.getByRole('heading', { level: 1, name: 'Alle Werte haben eine Herkunft' })).toBeVisible();
});

test('readers see everything but the names, and decide nothing', async ({ page }) => {
  await as(page, 'reader');
  await page.goto('/entries');
  await expect(page.getByRole('listitem').first()).toBeVisible();
  await expect(page.getByText('Mira Hofer')).toHaveCount(0);
  await expect(page.getByRole('button', { name: /Zurückziehen/ })).toHaveCount(0);
  await page.goto('/sources');
  await expect(page.getByRole('heading', { name: 'Verlauf' })).toBeVisible();
  await expect(page.getByRole('article')).toHaveCount(0);
  await page.goto('/deliveries/12');
  await expect(page.getByText('Für diese Seite fehlt die Berechtigung.')).toBeVisible();
});

test('on a phone nothing is wider than the screen, and the map has the place of the list', async ({ page }) => {
  await page.setViewportSize({ width: 360, height: 740 });
  for (const address of [EICHBERG, `/history${EICHBERG.slice(1)}&from=12-01&until=12-31`, '/history', '/entries', '/sources', '/search?month=7&minSunshineHours=6']) {
    await page.goto(address);
    await expect(page.getByRole('heading').first()).toBeVisible();
    await expect(page.getByRole('status', { name: /Lädt/ })).toHaveCount(0);
    expect(await page.evaluate(() => [...document.querySelectorAll('html, .page, .side')].filter((e) => e.scrollWidth > e.clientWidth + 1).map((e) => e.className)), address).toEqual([]);
  }
  const list = page.getByRole('list', { name: 'Treffer' });
  await expect(list).toBeVisible();
  await page.getByRole('button', { name: 'Karte', exact: true }).click();
  await expect(list).toBeHidden();
  await expect(region(page, 'Treffer auf der Karte')).toBeVisible();
});

test('the language changes everything at once', async ({ page }) => {
  await page.goto(EICHBERG);
  await page.getByRole('button', { name: 'Einstellungen' }).click();
  await page.getByText('English').click();
  await expect(page.getByRole('navigation')).toContainText('Sources');
  await expect(cell(page, '.* in July').first()).toBeVisible();
  // The day comes before the month, in a date field as in every text.
  await page.goto(`${EICHBERG}&from=2090-05-31&until=2090-06-02`);
  await expect(page.getByLabel('First day')).toHaveValue('31/05/2090');
  await expect(page.getByText('31 May to 2 June').first()).toBeVisible();
});
