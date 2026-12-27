import { createGroup, expectBalances, newExpense, openGroup, rupees, save, section } from './app';
import { DATABASE, sql } from './database';
import { expect, expectAccessible, test } from './fixtures';

test('expenses split equally, by amount and with several payers', async ({ person }) => {
  const [anna, ben, cara] = await Promise.all([person('Anna'), person('Ben'), person('Cara')]);
  const { page } = anna;
  await createGroup(page, 'Goa trip', [ben.email, cara.email]);

  await test.step('equally: 1000.20 paid by Anna', async () => {
    const form = await newExpense(page, 'Dinner', '1000.20');
    await expect(form.getByText('You get back ₹666.80')).toBeVisible();
    await expectAccessible(page);
    await save(page, form);
  });
  // 333.40 each. Anna 1000.20 - 333.40
  await expectBalances('Goa trip', [[anna, 666.80], [ben, -333.40], [cara, -333.40]]);

  await test.step('by amount: 2500.50 paid by Ben', async () => {
    await openGroup(page, 'Goa trip');
    const form = await newExpense(page, 'Hotel', '2500.50');
    await form.getByRole('group', { name: 'Who paid?' }).getByRole('button', { name: 'Ben' }).click();
    await form.getByRole('button', { name: 'By amount' }).click();
    await form.getByLabel('You share').fill('1000');
    await form.getByLabel('Ben share').fill('1000.50');
    await form.getByLabel('Cara share').fill('400');
    await expect(form.getByText('₹100.00 left to assign')).toBeVisible();
    await expect(form.getByRole('button', { name: 'Add expense' })).toBeDisabled();
    await form.getByLabel('Cara share').fill('500');
    await expect(form.getByText('Shares match the total')).toBeVisible();
    await expect(form.getByText('You owe ₹1,000.00')).toBeVisible();
    await expectAccessible(page);
    await save(page, form);
  });
  // Anna 666.80 - 1000, Ben -333.40 + 2500.50 - 1000.50, Cara -333.40 - 500
  await expectBalances('Goa trip', [[anna, -333.20], [ben, 1166.60], [cara, -833.40]]);

  await test.step('several payers: 900.00, Anna paid 100 and Ben 800', async () => {
    await openGroup(page, 'Goa trip');
    const form = await newExpense(page, 'Fuel', '900');
    await form.getByRole('button', { name: 'Several people' }).click();
    await form.getByLabel('You paid').fill('100');
    await form.getByLabel('Ben paid').fill('800');
    await expect(form.getByText('Payments match the total')).toBeVisible();
    await expect(form.getByText('You owe ₹200.00')).toBeVisible();
    await expectAccessible(page);
    await save(page, form);
  });
  // 300 each. Anna -333.20 + 100 - 300, Ben 1166.60 + 800 - 300, Cara -833.40 - 300
  await expectBalances('Goa trip', [[anna, -533.20], [ben, 1666.60], [cara, -1133.40]]);

  await test.step('spending by month, with the keyboard', async () => {
    // Dinner goes to another month of this year, whatever today is
    const now = new Intl.DateTimeFormat('en', { timeZone: 'Asia/Kolkata', year: 'numeric', month: 'numeric' }).formatToParts();
    const year = now.find(part => part.type === 'year')!.value;
    const [month, name] = now.find(part => part.type === 'month')!.value === '1' ? ['02', 'February'] : ['01', 'January'];
    await sql(DATABASE, `UPDATE expenses SET created_at = $1 WHERE name = 'Dinner' AND group_id =
      (SELECT group_id FROM group_members JOIN users USING (user_id) WHERE email = $2)`, [`${year}-${month}-15T06:00:00`, anna.email]);
    await openGroup(page, 'Goa trip');
    await expect(await section(page, 'Expenses')).toContainText('Hotel');
    await expectAccessible(page);
    await expect(await section(page, 'Balances')).toContainText('Cara pays Ben');
    await expectAccessible(page);
    const spending = await section(page, 'Spending');
    await expect(spending).toContainText('₹3,400.50'); // Hotel 2500.50 + Fuel 900
    await expect(spending).toContainText('Your share ₹1,300.00'); // 1000 + 300
    const chart = spending.getByRole('group', { name: `Spending by month, ${year}` });
    const bar = chart.getByRole('button', { name: `${name.slice(0, 3)}, ₹1,000.20` });
    await chart.getByRole('button').first().focus();
    if (month === '02') await page.keyboard.press('Tab');
    await expect(bar).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(spending.getByRole('heading', { name })).toBeVisible();
    await expect(spending).toContainText('Your share ₹333.40');
    await expectAccessible(page);
  });
});

test('losing the connection while saving and trying again saves the expense once', async ({ person }) => {
  const [anna, ben] = await Promise.all([person('Anna'), person('Ben')]);
  const { page } = anna;
  await createGroup(page, 'Flat 302', [ben.email]);
  const form = await newExpense(page, 'Groceries', '250');
  const button = form.getByRole('button', { name: 'Add expense' });
  const failed = form.getByRole('alert').filter({ hasText: 'Could not add the expense. Please try again.' });

  await test.step('no connection: nothing arrives', async () => {
    await page.context().setOffline(true);
    await button.click();
    await expect(failed).toBeVisible();
    await expectAccessible(page);
    await page.context().setOffline(false);
  });

  await test.step('the request arrives, the answer is lost', async () => {
    const lost = page.waitForEvent('requestfailed', request => request.url().endsWith('/AddExpense'));
    await page.route('**/api/Expense/AddExpense', async route => {
      expect((await route.fetch()).ok()).toBe(true);
      await route.abort('connectionreset');
    }, { times: 1 });
    await button.click();
    await lost;
    await expect(failed).toBeVisible();
    await expect(form.getByLabel('Amount', { exact: true })).toHaveValue('250');
  });

  await save(page, form);
  await expect(page.getByRole('main').getByText('Groceries')).toHaveCount(1);
  await expect(page.getByRole('main')).toContainText(rupees(250));
  await expectBalances('Flat 302', [[anna, 125], [ben, -125]]); // 250 / 2, not twice
});
