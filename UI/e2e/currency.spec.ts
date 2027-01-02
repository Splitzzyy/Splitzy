import { createGroup, newExpense, openGroup, save } from './app';
import { expect, expectAccessible, test } from './fixtures';

test('groups in dollars and in rupees are never added together', async ({ person }) => {
  const [anna, ben] = await Promise.all([person('Anna'), person('Ben')]);

  await test.step('Anna picks the currency of a new group, and another one before the first expense', async () => {
    const { page } = anna;
    await createGroup(page, 'New York', [ben.email], 'EUR');
    const main = page.getByRole('main');
    await expect(main).toContainText('EUR · Euro');
    await expectAccessible(page);
    await main.getByRole('button', { name: 'Change currency' }).click();
    const form = page.getByRole('dialog', { name: 'Change currency' });
    await form.getByLabel('Currency').selectOption('USD');
    await expectAccessible(page);
    await form.getByRole('button', { name: 'Save' }).click();
    await expect(main).toContainText('USD · US Dollar');

    const expense = await newExpense(page, 'Hotel', '200');
    await expect(expense).toContainText('$100.00');
    await save(page, expense);
    await expect(main).toContainText("You're owed$100.00");
    await expect(main.getByRole('button', { name: 'Change currency' })).toHaveCount(0);
  });

  await createGroup(anna.page, 'Flat', [ben.email]);
  await save(anna.page, await newExpense(anna.page, 'Rent', '1000'));

  const { page } = ben;
  const home = page.getByRole('main');
  const annasRow = page.getByRole('region', { name: 'People' }).getByRole('listitem').filter({ hasText: 'Anna' });
  const choose = page.getByRole('group', { name: 'Currency' });

  await test.step('Ben sees one currency at a time on Home', async () => {
    await page.goto('/dashboard');
    await expect(annasRow).toContainText('You owe ₹500.00');
    await expect(home).toContainText('Across your INR groups');
    await expectAccessible(page);
    await annasRow.getByRole('button', { name: 'Also $100.00 in USD' }).click();
    await expect(annasRow.getByRole('button', { name: 'Settle up' })).toBeFocused();
    await expect(annasRow).toContainText('You owe $100.00');
    await expect(home).toContainText('Across your USD groups');
    await choose.getByRole('button', { name: 'INR you owe' }).click();
    await expect(home).toContainText('Across your INR groups');
    await choose.getByRole('button', { name: 'USD you owe' }).click();
    await expectAccessible(page);
    await page.reload();
    await expect(annasRow).toContainText('You owe $100.00');
  });

  await test.step('paying the dollars leaves the rupees', async () => {
    await annasRow.getByRole('button', { name: 'Settle up' }).click();
    const form = page.getByRole('dialog', { name: 'Settle up' });
    await expect(form.getByText('This settles everything in USD with Anna')).toBeVisible();
    await expectAccessible(page);
    await form.getByRole('button', { name: 'Record payment' }).click();
    await page.getByText('You paid Anna $100.00').hover(); // it stays while the pointer is on it
    await expect(annasRow).toContainText('You owe ₹500.00');
    await expect(choose).toBeHidden();
    await page.getByRole('button', { name: 'Undo' }).click();
    await expect(annasRow).toContainText('You owe $100.00');
  });

  await test.step('an expense added from Home starts in a group with the currency shown', async () => {
    await page.getByRole('button', { name: 'Add expense' }).filter({ visible: true }).first().click();
    const form = page.getByRole('dialog', { name: 'Add expense' });
    await expect(form.getByLabel('Group').locator('option:checked')).toHaveText('New York · USD');
    await form.getByLabel('Amount', { exact: true }).fill('50');
    await form.getByLabel('What was it for?').fill('Taxi');
    await expect(form).toContainText('$25.00');
    await expectAccessible(page);
    await save(page, form);
    await expect(annasRow).toContainText('You owe $75.00');
  });

  await test.step('Activity names the amounts in the currency of their group', async () => {
    await page.goto('/recent-activity');
    await expect(home.getByRole('listitem').filter({ hasText: 'Anna changed the currency from EUR to USD' })).toBeVisible();
    await expect(home.getByRole('button', { name: /^Taxi/ })).toContainText('$25.00');
    await expect(home.getByRole('button', { name: /^Rent/ })).toContainText('₹500.00');
  });

  await openGroup(anna.page, 'New York');
  await expect(anna.page.getByRole('main')).toContainText('$75.00');
});
