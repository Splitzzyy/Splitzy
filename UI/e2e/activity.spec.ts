import { createGroup, expectBalances, newExpense, openGroup, save, section } from './app';
import { DATABASE, sql } from './database';
import { expect, expectAccessible, test } from './fixtures';

test('an expense opened from Activity is edited and deleted, and the balances follow', async ({ person }) => {
  const [anna, ben] = await Promise.all([person('Anna'), person('Ben')]);
  const { page } = anna;
  await createGroup(page, 'Goa trip', [ben.email]);
  await save(page, await newExpense(page, 'Dinner', '800'));
  await expectBalances('Goa trip', [[anna, 400], [ben, -400]]); // 800 / 2

  await page.goto('/recent-activity');
  const row = page.getByRole('main').getByRole('button', { name: /Dinner/ });
  await expect(row).toBeVisible();
  await expectAccessible(page);
  await row.click();
  // A panel next to the list on a wide screen, a dialog on a small one
  const details = page.getByRole('region', { name: 'Expense' }).or(page.getByRole('dialog', { name: 'Expense', exact: true }));
  await expect(details).toContainText('₹800.00');
  await expectAccessible(page);

  await details.getByRole('button', { name: 'Edit expense' }).click();
  const form = page.getByRole('dialog', { name: 'Edit expense' });
  await expect(form.getByLabel('Amount', { exact: true })).toHaveValue('800');
  await form.getByLabel('Amount', { exact: true }).fill('1000.50');
  await form.getByRole('button', { name: 'By amount' }).click();
  await form.getByLabel('You share').fill('700.25');
  await form.getByLabel('Ben share').fill('300.25');
  await expectAccessible(page);
  await form.getByRole('button', { name: 'Save changes' }).click();
  await expect(page.getByText('Expense saved')).toBeVisible();
  await expect(details).toContainText('₹1,000.50');
  await details.getByRole('button', { name: 'History' }).click();
  const events = details.locator('app-expense-history').getByRole('listitem');
  await expect(events).toHaveCount(2);
  for (const change of ['You edited this', 'Total: ₹800.00 to ₹1,000.50', 'Your share: ₹400.00 to ₹700.25', "Ben's share: ₹400.00 to ₹300.25"])
    await expect(events.first()).toContainText(change);
  for (const start of ['You added this', '₹800.00', 'you ₹400.00', 'Ben ₹400.00'])
    await expect(events.last()).toContainText(start);
  await expectAccessible(page);
  await expectBalances('Goa trip', [[anna, 300.25], [ben, -300.25]]); // 1000.50 - 700.25

  await page.goto('/recent-activity');
  await expect(page.getByRole('main').getByRole('button', { name: /You edited "Dinner" ₹800\.00 to ₹1,000\.50/ })).toBeVisible();
  await expect(page.getByRole('main').getByRole('button', { name: /^Dinner.*₹400\.00/ })).toBeVisible(); // as it was added
  await page.getByRole('main').getByRole('button', { name: /You edited "Dinner"/ }).click();
  await details.getByRole('button', { name: 'Delete' }).click();
  await expect(details).toContainText('Delete this expense?');
  await expectAccessible(page);
  await details.getByRole('button', { name: 'Delete expense' }).click();
  await expect(page.getByText('Expense deleted')).toBeVisible();
  await expectBalances('Goa trip', [[anna, 0], [ben, 0]]);

  // Ben restores it, from the row of the deletion
  await ben.page.goto('/recent-activity');
  await ben.page.getByRole('main').getByRole('button', { name: /Anna deleted "Dinner"/ }).click();
  const deleted = ben.page.getByRole('region', { name: 'Expense' }).or(ben.page.getByRole('dialog', { name: 'Expense', exact: true }));
  await expect(deleted).toContainText('Deleted by Anna, Today');
  await deleted.getByRole('button', { name: 'History' }).click();
  await expect(deleted.locator('app-expense-history').getByRole('listitem')).toHaveCount(3);
  await expect(deleted.getByRole('button', { name: 'Edit expense' })).toHaveCount(0);
  await expectAccessible(ben.page);
  await deleted.getByRole('button', { name: 'Restore expense' }).click();
  await expect(ben.page.getByText('Expense restored')).toBeVisible();
  await expect(deleted.getByRole('button', { name: 'Edit expense' })).toBeFocused();
  await expectBalances('Goa trip', [[anna, 300.25], [ben, -300.25]]);
});

test('an expense is opened from Home, then edited and deleted on the group page', async ({ person }) => {
  const [anna, ben] = await Promise.all([person('Anna'), person('Ben')]);
  const { page } = anna;
  await createGroup(page, 'Flat 302', [ben.email]);
  await save(page, await newExpense(page, 'Curtains', '1200'));
  const details = page.getByRole('dialog', { name: 'Expense', exact: true });

  await page.goto('/dashboard');
  await page.getByRole('region', { name: 'Latest activity' }).getByRole('button', { name: /Curtains/ }).click();
  await expect(details).toContainText('₹1,200.00');
  await expectAccessible(page);

  await openGroup(page, 'Flat 302');
  await (await section(page, 'Expenses')).getByRole('button', { name: /Curtains/ }).click();
  await expect(details).toContainText('₹1,200.00');
  await expectAccessible(page);
  await details.getByRole('button', { name: 'Edit expense' }).click();
  const form = page.getByRole('dialog', { name: 'Edit expense' });
  await form.getByLabel('Amount', { exact: true }).fill('1500');
  await form.getByRole('button', { name: 'Save changes' }).click();
  await expect(details).toContainText('₹1,500.00');
  await expectBalances('Flat 302', [[anna, 750], [ben, -750]]); // 1500 / 2

  await openGroup(page, 'Flat 302');
  await (await section(page, 'Expenses')).getByRole('button', { name: /Curtains/ }).click();
  await details.getByRole('button', { name: 'Delete' }).click();
  await details.getByRole('button', { name: 'Delete expense' }).click();
  await expect(page.getByRole('heading', { name: 'Ready for the first expense' })).toBeVisible();
  await page.getByRole('button', { name: 'Undo' }).click();
  await expect(page.getByText('Expense restored')).toBeVisible();
  await expect((await section(page, 'Expenses')).getByRole('button', { name: /Curtains/ })).toBeVisible();
  await expectBalances('Flat 302', [[anna, 750], [ben, -750]]);
});

test('Activity shows older entries on request, and keeps them after a change', async ({ person }) => {
  const [anna, ben] = await Promise.all([person('Anna'), person('Ben')]);
  const { page } = anna;
  await createGroup(page, 'Goa trip', [ben.email]);
  await save(page, await newExpense(page, 'Dinner', '800'));
  // 70 more, one minute apart: Old 1 is the newest of them. By SQL, the app would need 70 requests
  await sql(DATABASE, `INSERT INTO expenses (group_id, name, amount, paid_by_user_id, updated_by_userid, split_per, expense_category, created_at)
    SELECT e.group_id, 'Old ' || n, 10, e.paid_by_user_id, e.updated_by_userid, e.split_per, e.expense_category, e.created_at - n * interval '1 minute'
    FROM expenses e JOIN users u ON u.user_id = e.paid_by_user_id, generate_series(1, 70) n WHERE e.name = 'Dinner' AND u.email = $1`, [anna.email]);

  await page.goto('/recent-activity');
  const main = page.getByRole('main');
  const rows = main.locator('li[data-row]');
  const row = (name: string) => rows.filter({ has: page.getByText(name, { exact: true }) });
  await expect(rows).toHaveCount(50);
  await expect(row('Old 70')).toHaveCount(0);
  await main.getByRole('button', { name: 'Payments' }).click();
  await expect(main.getByText('No payments in the latest 50 entries')).toBeVisible();
  await main.getByRole('button', { name: 'All', exact: true }).click();
  await expect(rows).toHaveCount(50); // drawn a few at a time
  await expectAccessible(page);

  const last = Number((await main.getByText(/^Old \d+$/).last().textContent())!.slice(4)); // not innerText: it is empty while the row is out of sight
  await main.getByRole('button', { name: 'Show older' }).click();
  await expect(row(`Old ${last + 1}`)).toBeFocused();
  await expect(row('Old 70')).toHaveCount(1);
  await expect(main.getByRole('button', { name: 'Show older' })).toHaveCount(0);
  await expectAccessible(page);

  await row('Dinner').getByRole('button').click();
  const details = page.getByRole('region', { name: 'Expense' }).or(page.getByRole('dialog', { name: 'Expense', exact: true }));
  await details.getByRole('button', { name: 'Delete' }).click();
  await details.getByRole('button', { name: 'Delete expense' }).click();
  await expect(row('You deleted "Dinner"')).toHaveCount(1);
  await expect(row('Old 70')).toHaveCount(1);
});
