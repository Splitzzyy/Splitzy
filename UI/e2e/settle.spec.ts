import { Route } from '@playwright/test';
import { createGroup, expectBalances, newExpense, openGroup, openPayment, rupees, save, section } from './app';
import { expect, expectAccessible, test } from './fixtures';

test('two people record the same payment at once: one is refused', async ({ person }) => {
  const [anna, ben] = await Promise.all([person('Anna'), person('Ben')]);
  await createGroup(anna.page, 'Office lunch', [ben.email]);
  await save(anna.page, await newExpense(anna.page, 'Thali', '640'));
  await openGroup(ben.page, 'Office lunch');

  // Both requests are held until both are there, then sent together
  const waiting: Route[] = [];
  const forms = await Promise.all([anna, ben].map(async ({ name, page }) => {
    await page.route('**/api/Settleup/settle-up', async route => {
      waiting.push(route);
      if (waiting.length === 2) await Promise.all(waiting.map(one => one.continue()));
    }, { times: 1 });
    const form = await (name === 'Anna' ? openPayment(page, 'Ben pays you', 'Got paid') : openPayment(page, 'You pay Anna', 'Settle up'));
    await expect(form.getByLabel('Amount')).toHaveValue('320.00'); // 640 / 2
    await form.getByRole('button', { name: 'Record payment' }).click();
    return form;
  }));

  const recorded = [anna.page.getByText('Ben paid you ₹320.00'), ben.page.getByText('You paid Anna ₹320.00')];
  const refused = forms.map(form => form.getByRole('alert').filter({ hasText: /^The balance has changed\. (Ben owes you|You owe Anna) nothing now\.$/ }));
  const outcome = await Promise.all([0, 1].map(async i => {
    await expect(recorded[i].or(refused[i])).toBeVisible();
    return await recorded[i].isVisible() ? 'recorded' : 'refused';
  }));
  expect(outcome.sort()).toEqual(['recorded', 'refused']);
  await expectBalances('Office lunch', [[anna, 0], [ben, 0]]);
});

test('part of a debt is paid from Home or the group page and taken back with Undo', async ({ person }) => {
  const [anna, ben, cara] = await Promise.all([person('Anna'), person('Ben'), person('Cara')]);
  await createGroup(anna.page, 'Goa trip', [ben.email, cara.email]);
  await save(anna.page, await newExpense(anna.page, 'Hotel', '2701.50'));
  const before: Parameters<typeof expectBalances>[1] = [[anna, 1801], [ben, -900.50], [cara, -900.50]]; // 900.50 each
  await expectBalances('Goa trip', before);

  const { page } = ben;
  await page.goto('/dashboard');
  const annasRow = page.getByRole('region', { name: 'People' }).getByRole('listitem').filter({ hasText: 'Anna' });
  await expect(annasRow).toContainText(`You owe ${rupees(900.50)}`);
  await expect(page.getByRole('region', { name: 'Latest activity' }).getByRole('button', { name: /Hotel/ })).toBeVisible();
  await expectAccessible(page);
  await annasRow.getByRole('button', { name: 'Settle up' }).click();
  const form = page.getByRole('dialog', { name: 'Settle up' });
  await expect(form.getByLabel('Amount')).toHaveValue('900.50');
  await form.getByLabel('Amount').fill('400.25');
  await expect(form.getByText('You will still owe ₹500.25')).toBeVisible();
  await expectAccessible(page);
  await form.getByRole('button', { name: 'Record payment' }).click();

  await page.getByText('You paid Anna ₹400.25').hover(); // it stays while the pointer is on it
  await expect(annasRow).toContainText(`You owe ${rupees(500.25)}`);
  await anna.page.goto('/all-groups');
  await expect(anna.page.getByRole('main').getByRole('link', { name: 'Goa trip' })).toContainText(`You get ${rupees(1400.75)}`, { useInnerText: true }); // 1801 - 400.25
  await expectAccessible(page);

  await page.getByRole('button', { name: 'Undo' }).click();
  await expect(page.getByText('Payment taken back')).toBeVisible();
  await expect(annasRow).toContainText(`You owe ${rupees(900.50)}`);
  await expectBalances('Goa trip', before);

  await test.step('Anna got a part from Ben, and takes it back', async () => {
    await openGroup(anna.page, 'Goa trip');
    const got = await openPayment(anna.page, 'Ben pays you', 'Got paid');
    await got.getByLabel('Amount').fill('300.50');
    await got.getByRole('button', { name: 'Record payment' }).click();
    await anna.page.getByText('Ben paid you ₹300.50').hover();
    await expect(anna.page.getByRole('region', { name: 'Balances' })).toContainText(`Ben pays you${rupees(600)}`);
    await anna.page.getByRole('button', { name: 'Undo' }).click();
    await expect(anna.page.getByText('Payment taken back')).toBeVisible();
    await expect(anna.page.getByRole('region', { name: 'Balances' })).toContainText(`Ben pays you${rupees(900.50)}`);
    await expectBalances('Goa trip', before);
  });

  await test.step('Cara records that Ben paid Anna', async () => {
    await openGroup(cara.page, 'Goa trip');
    const others = await openPayment(cara.page, 'Ben pays Anna', 'Record payment');
    await expect(others).toContainText('Ben paid Anna, in Goa trip');
    await expectAccessible(cara.page);
    await others.getByRole('button', { name: 'Record payment' }).click();
    await expect(cara.page.getByText('Ben paid Anna ₹900.50')).toBeVisible();
    await expectBalances('Goa trip', [[anna, 900.50], [ben, 0], [cara, -900.50]]);

    await openGroup(cara.page, 'Goa trip');
    const expenses = await section(cara.page, 'Expenses');
    await expenses.getByLabel('Search expenses').fill('ben 900.50');
    await expect(expenses.getByRole('listitem')).toHaveCount(1);
    await expenses.getByRole('listitem').getByRole('button', { name: /Ben paid Anna/ }).click();
    const details = cara.page.getByRole('dialog', { name: 'Payment' });
    await expect(details).toContainText(/Recorded by\s*You/);
    await expectAccessible(cara.page);
  });

  await test.step('Ben sees in Activity who recorded it, and undoes it there', async () => {
    const main = ben.page.getByRole('main');
    await ben.page.goto('/recent-activity');
    await main.getByRole('button', { name: /You paid Anna/ }).click();
    await expect(ben.page).toHaveURL(/\?payment=\d+$/);
    await expect(ben.page.getByText(/^Recorded by$/)).toBeVisible();
    await expect(ben.page.getByRole('definition').filter({ hasText: 'Cara' })).toBeVisible();
    await expectAccessible(ben.page);
    await ben.page.getByRole('button', { name: 'Undo', exact: true }).click();
    await expect(ben.page.getByText('Undo this payment?')).toBeVisible();
    await expectAccessible(ben.page);
    await ben.page.getByRole('button', { name: 'Undo payment' }).click();
    await expect(main.getByRole('listitem').filter({ hasText: 'You removed a payment of ₹900.50' })).toBeVisible();
    await expect(main.getByRole('button', { name: /You paid Anna/ })).toHaveCount(0);
    await expectBalances('Goa trip', before);
  });
});

test('everything with a person is settled across groups with one payment, and taken back with Undo', async ({ person }) => {
  const [anna, ben, cara] = await Promise.all([person('Anna'), person('Ben'), person('Cara')]);
  await createGroup(anna.page, 'Flat', [ben.email, cara.email]);
  await save(anna.page, await newExpense(anna.page, 'Rent', '1500')); // Ben and Cara owe Anna 500 each
  await createGroup(ben.page, 'Goa', [anna.email]);
  await save(ben.page, await newExpense(ben.page, 'Hotel', '400')); // Anna owes Ben 200
  const flat = (bens: number): Parameters<typeof expectBalances>[1] => [[anna, 500 - bens], [ben, bens], [cara, -500]];
  await expectBalances('Flat', flat(-500));

  const { page } = ben;
  await page.goto('/dashboard');
  const annasRow = page.getByRole('region', { name: 'People' }).getByRole('listitem').filter({ hasText: 'Anna' });
  await expect(annasRow).toContainText(`You owe ${rupees(300)}`);
  await annasRow.getByRole('button', { name: 'Settle up' }).click();
  const form = page.getByRole('dialog', { name: 'Settle up' });
  const everything = form.getByRole('region', { name: 'Settle everything with Anna' });
  await expect(everything).toContainText(rupees(300));
  await expect(form.getByRole('listitem')).toHaveText([/Flat.*You owe Anna.*₹500\.00/, /Goa.*Anna owes you.*₹200\.00/]);
  await expectAccessible(page);

  await test.step('a new expense meanwhile: the new amount has to be confirmed', async () => {
    await openGroup(anna.page, 'Goa');
    await save(anna.page, await newExpense(anna.page, 'Taxi', '100')); // Anna owes Ben 150 now
    await form.getByRole('button', { name: 'Settle everything' }).click();
    await expect(form.getByRole('alert')).toHaveText('The balance has changed. You owe Anna ₹350.00 now.');
    await expect(everything).toContainText(rupees(350));
    await expectAccessible(page);
  });

  await form.getByRole('button', { name: 'Settle everything' }).click();
  await page.getByText('You paid Anna ₹350.00').hover(); // it stays while the pointer is on it
  await expect(annasRow).toBeHidden();
  await anna.page.goto('/dashboard');
  await expect(anna.page.getByRole('region', { name: 'People' }).getByRole('listitem')).toHaveText([/Cara/]);
  await expect(anna.page.getByRole('region', { name: 'Latest activity' }).getByRole('listitem').filter({ hasText: /Ben paid you|You paid Ben/ })).toHaveCount(2);

  await page.getByRole('button', { name: 'Undo' }).click();
  await expect(page.getByText('Payment taken back')).toBeVisible();
  await expect(annasRow).toContainText(`You owe ${rupees(350)}`);
  await expectBalances('Flat', flat(-500));
  await expectBalances('Goa', [[anna, -150], [ben, 150]]);

  await test.step('Anna records from Home that Ben paid for everything, and takes it back', async () => {
    await anna.page.goto('/dashboard');
    const bensRow = anna.page.getByRole('region', { name: 'People' }).getByRole('listitem').filter({ hasText: 'Ben' });
    await expect(bensRow).toContainText(/Owes you ₹350\.00\s*across 2 groups/);
    await expectAccessible(anna.page);
    await bensRow.getByRole('button', { name: 'Got paid' }).click();
    const got = anna.page.getByRole('dialog', { name: 'Record payment' });
    await expect(got.getByRole('region', { name: 'Settle everything with Ben' })).toContainText('Ben paid you, for 2 groups together');
    await got.getByRole('button', { name: 'Settle everything' }).click();
    await anna.page.getByText('Ben paid you ₹350.00').hover();
    await expect(bensRow).toBeHidden();
    await anna.page.getByRole('button', { name: 'Undo' }).click();
    await expect(bensRow).toContainText(`Owes you ${rupees(350)}`);
    await expectBalances('Flat', flat(-500));
    await expectBalances('Goa', [[anna, -150], [ben, 150]]);
  });
});
