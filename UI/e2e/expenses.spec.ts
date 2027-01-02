import { readFile } from 'node:fs/promises';
import { createGroup, expectBalances, newExpense, openGroup, openMembers, pickDate, rupees, save, section } from './app';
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
    await (await section(page, 'Expenses')).getByLabel('Search expenses').fill('dinner');
    const form = await newExpense(page, 'Fuel', '900');
    await form.getByRole('button', { name: 'Several people' }).click();
    await form.getByLabel('You paid').fill('100');
    await form.getByLabel('Ben paid').fill('800');
    await expect(form.getByText('Payments match the total')).toBeVisible();
    await expect(form.getByText('You owe ₹200.00')).toBeVisible();
    await expectAccessible(page);
    await save(page, form);
    const expenses = await section(page, 'Expenses');
    await expect(expenses.getByLabel('Search expenses')).toHaveValue('');
    await expect(expenses).toContainText('Fuel');
  });
  // 300 each. Anna -333.20 + 100 - 300, Ben 1166.60 + 800 - 300, Cara -833.40 - 300
  await expectBalances('Goa trip', [[anna, -533.20], [ben, 1666.60], [cara, -1133.40]]);

  await test.step('search in the group: by name, person and amount', async () => {
    await openGroup(page, 'Goa trip');
    const expenses = await section(page, 'Expenses');
    const rows = expenses.getByRole('listitem');
    const search = expenses.getByLabel('Search expenses');
    await expect(rows).toHaveCount(3);
    for (const [words, found] of [['dinn', 'Dinner'], ['ben paid 2500', 'Hotel'], ['900', 'Fuel']]) {
      await search.fill(words);
      await expect(rows).toHaveCount(1);
      await expect(rows).toContainText(found);
    }
    await search.fill('nothing like this');
    await expect(rows).toHaveCount(0);
    await expectAccessible(page);
    await expenses.getByRole('button', { name: 'Clear search' }).click();
    await expect(rows).toHaveCount(3);
    await expect(search).toBeFocused();
  });

  await test.step('export: all expenses, also during a search, with the keyboard', async () => {
    await (await section(page, 'Expenses')).getByLabel('Search expenses').fill('dinner');
    const details = await openMembers(page, 'Goa trip');
    await expectAccessible(page);
    await details.getByRole('button', { name: 'Export expenses' }).focus();
    const [file] = await Promise.all([page.waitForEvent('download'), page.keyboard.press('Enter')]);
    expect(file.suggestedFilename()).toMatch(/^Goa[ _]trip_Expenses\.csv$/); // WebKit on Linux replaces the space
    const [head, ...lines] = (await readFile(await file.path(), 'utf8')).split('\n');
    expect(head).toBe('\uFEFFDate,Expense Name,Amount,Paid By,You Owe,You Lent,Currency');
    expect(lines.map(line => line.replace(/^\d+\/\d+\/\d{4},/, '')).sort()).toEqual([
      '"Dinner",1000.2,"Anna",0,666.8,INR', '"Fuel",900,"Anna +1",200,0,INR', '"Hotel",2500.5,"Ben",1000,0,INR']);
  });

  await test.step('spending by month, with the keyboard', async () => {
    // Dinner goes to another month of this year, whatever today is
    const now = new Intl.DateTimeFormat('en', { timeZone: 'Asia/Kolkata', year: 'numeric', month: 'numeric' }).formatToParts();
    const year = now.find(part => part.type === 'year')!.value;
    const [month, name] = now.find(part => part.type === 'month')!.value === '1' ? ['02', 'February'] : ['01', 'January'];
    await sql(DATABASE, `UPDATE expenses SET expense_date = $1 WHERE name = 'Dinner' AND group_id =
      (SELECT group_id FROM group_members JOIN users USING (user_id) WHERE email = $2)`, [`${year}-${month}-15`, anna.email]);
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

test('expenses in several categories add up under the right one', async ({ person }) => {
  const [anna, ben] = await Promise.all([person('Anna'), person('Ben')]);
  const { page } = anna;
  await createGroup(page, 'Flat 302', [ben.email]);
  const add = async (name: string, amount: string, category: string, pick = false) => {
    const form = await newExpense(page, name, amount);
    if (pick) await form.getByLabel('Category').selectOption({ label: category });
    await expect(form.getByLabel('Category').locator('option:checked')).toHaveText(category);
    await save(page, form);
  };
  const expectSpending = async (...rows: string[]) => {
    await expect((await section(page, 'Spending')).getByRole('listitem')).toHaveText(rows.map(row => new RegExp(`^\\s*${row.replace(/ /g, '\\s*')}\\s*$`)));
  };

  await add('panner, bread, sauce, sabji, oil', '600', 'Food');
  await add('Blinkit', '400', 'Food');
  await add('Uber to airport', '500', 'Transportation');
  await add('Movie tickets', '300', 'Entertainment');
  await add('Pharmacy', '120', 'Healthcare');
  await add('Xyz', '80', 'Education', true); // picked by hand
  await expectSpending('Food ₹1,000.00 50%', 'Transportation ₹500.00 25%', 'Entertainment ₹300.00 15%', 'Healthcare ₹120.00 6%', 'Education ₹80.00 4%');

  await (await section(page, 'Expenses')).getByRole('button', { name: /Blinkit/ }).click();
  const details = page.getByRole('dialog', { name: 'Expense', exact: true });
  await expect(details).toContainText('Food');
  await details.getByRole('button', { name: 'Edit expense' }).click();
  const form = page.getByRole('dialog', { name: 'Edit expense' });
  await form.getByLabel('Category').selectOption({ label: 'Shopping' });
  await form.getByLabel('What was it for?').fill('Blinkit groceries'); // the name doesn't change a category that was picked
  await form.getByRole('button', { name: 'Save changes' }).click();
  await expect(details).toContainText('Shopping');

  await openGroup(page, 'Flat 302');
  await expectSpending('Food ₹600.00 30%', 'Transportation ₹500.00 25%', 'Shopping ₹400.00 20%', 'Entertainment ₹300.00 15%', 'Healthcare ₹120.00 6%', 'Education ₹80.00 4%');
});

test('a long group name shows its first line in the expense form', async ({ person }) => {
  const { page } = await person('Anna');
  await createGroup(page, 'Goa trip with everyone from the office', []);
  const form = await newExpense(page, 'Dinner', '100');
  const group = form.getByLabel('Group', { exact: true });
  await expect(form.getByLabel('Category').locator('option:checked')).toHaveText('Food'); // guessed from the name; it moves the group
  const before = await group.screenshot();
  await group.evaluate(select => select.querySelector('option')!.append(' and their families'.repeat(4)));
  // More lines below it don't move it
  expect(before.equals(await group.screenshot())).toBe(true);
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

test('an expense gets another date and a note, and keeps them after Undo', async ({ person }) => {
  const [anna, ben] = await Promise.all([person('Anna'), person('Ben')]);
  const { page } = anna;
  // Never this year or the year before, whatever today is
  const [day, label, before, beforeLabel] = ['2024-02-29', 'Thu 29 Feb 2024', '2023-12-31', 'Sun 31 Dec 2023'];
  await createGroup(page, 'Goa trip', [ben.email]);
  const form = await newExpense(page, 'Boat', '500');
  await pickDate(form, day);
  await form.getByLabel('Note').fill('Paid in cash\n<b>Ben</b> has the bill');
  await expectAccessible(page);
  await save(page, form);
  await save(page, await newExpense(page, 'Tea', '40'));

  const expenses = await section(page, 'Expenses');
  await expect(expenses.getByRole('heading', { level: 3 })).toHaveText(['Today', label]);
  await expect(await section(page, 'Spending')).toContainText('₹40.00'); // this month, without the boat
  await (await section(page, 'Expenses')).getByRole('button', { name: /Boat/ }).click();
  const details = page.getByRole('region', { name: 'Expense', exact: true }).or(page.getByRole('dialog', { name: 'Expense', exact: true }));
  await expect(details).toContainText(label);
  await expect(details.getByText('<b>Ben</b> has the bill')).toBeVisible();

  await details.getByRole('button', { name: 'Edit expense' }).click();
  const edit = page.getByRole('dialog', { name: 'Edit expense' });
  await expect(edit.getByRole('button', { name: `Date, ${label}` })).toBeVisible();
  await pickDate(edit, before);
  await edit.getByLabel('Note').fill('');
  await edit.getByRole('button', { name: 'Save changes' }).click();
  await expect(edit).toBeHidden();
  await details.getByRole('button', { name: 'History' }).click();
  const last = details.locator('app-expense-history').getByRole('listitem').first();
  await expect(last).toContainText(`Date: ${label} to ${beforeLabel}`);
  await expect(last).toContainText('Note removed');
  await expect(details.getByText('has the bill')).toHaveCount(0);

  await details.getByRole('button', { name: 'Edit expense' }).click();
  await edit.getByLabel('Note').fill('Ask Ben');
  await edit.getByRole('button', { name: 'Save changes' }).click();
  await expect(edit).toBeHidden();
  await details.getByRole('button', { name: 'Delete' }).click();
  await details.getByRole('button', { name: 'Delete expense' }).click();
  await page.getByRole('button', { name: 'Undo' }).click();
  await expect(page.getByText('Expense restored')).toBeVisible(); // loading a page would cancel the request
  await openGroup(page, 'Goa trip');
  await expect((await section(page, 'Expenses')).getByRole('heading', { level: 3 })).toHaveText(['Today', beforeLabel]);
  await page.getByRole('button', { name: /Boat/ }).click();
  await expect(details.getByText('Ask Ben')).toBeVisible();
});

test('the buttons of the question about deleting stay in place when the history arrives', async ({ person }) => {
  const [anna, ben] = await Promise.all([person('Anna'), person('Ben')]);
  const { page } = anna;
  await createGroup(page, 'Goa trip', [ben.email]);
  await save(page, await newExpense(page, 'Dinner', '800'));
  let answer!: () => void;
  const held = new Promise<void>(resolve => answer = resolve);
  await page.route('**/Expense/*/history*', async route => {
    await held;
    await route.continue();
  });

  await (await section(page, 'Expenses')).getByRole('button', { name: /Dinner/ }).click();
  const details = page.getByRole('dialog', { name: 'Expense', exact: true });
  await details.getByRole('button', { name: 'History' }).click();
  await details.getByRole('button', { name: 'Delete' }).click();
  const [keep, confirm] = ['Keep it', 'Delete expense'].map(name => details.getByRole('button', { name }));
  await expect(keep).toBeFocused();
  await expect(details.getByText('Loading history')).toBeAttached();
  const places = () => Promise.all([keep, confirm].map(button => button.boundingBox()));
  const before = await places();
  const { x, y, width, height } = before[1]!;
  await page.mouse.move(x + width / 2, y + height / 2);

  answer();
  await expect(details.getByText('You added this')).toBeAttached();
  expect.soft(await places()).toEqual(before);
  await page.mouse.down(); // where the button was when the person aimed at it
  await page.mouse.up();
  await expect(page.getByText('Expense deleted')).toBeVisible();
});
