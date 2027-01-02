import { createGroup, expectBalances, newExpense, openGroup, openMembers, openPayment, save } from './app';
import { expect, expectAccessible, logIn, newEmail, PASSWORD, test, verificationToken } from './fixtures';

test('someone new joins by invite link in a second browser session', async ({ person, visit }) => {
  const [anna, ben] = await Promise.all([person('Anna'), person('Ben')]);
  await createGroup(anna.page, 'Ladakh', [ben.email]);
  const members = await openMembers(anna.page, 'Ladakh');
  const link = await members.getByLabel('Invite link').inputValue();
  await expectAccessible(anna.page);

  const page = await visit();
  const email = newEmail('cara');
  await page.goto(link);
  await expect(page.getByRole('heading', { name: "You're invited to a group" })).toBeVisible();
  await expectAccessible(page);
  await page.getByRole('link', { name: 'Create an account' }).click();
  await page.getByLabel('Name').fill('Cara');
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password', { exact: true }).fill(PASSWORD);
  await page.getByRole('button', { name: 'Create account' }).click();
  await expect(page.getByRole('heading', { name: 'Check your email' })).toBeVisible();
  await page.goto(`/verify-email?token=${await verificationToken(email)}`);
  await page.getByRole('link', { name: 'Log in' }).click();
  await logIn(page, email);

  await expect(page.getByRole('heading', { name: 'Anna invited you' })).toBeVisible();
  await expect(page.getByText('Created by Anna · 2 members')).toBeVisible();
  await expectAccessible(page);
  await page.getByRole('button', { name: 'Join group' }).click();
  await expect(page.getByRole('heading', { name: 'Ladakh', level: 1 })).toBeVisible();

  await anna.page.reload();
  await expect(anna.page.getByText('3 members', { exact: true })).toBeVisible();
  await openMembers(anna.page, 'Ladakh');
  await expect(anna.page.getByRole('dialog', { name: 'Ladakh' }).getByRole('listitem').filter({ hasText: email })).toContainText('Cara');
});

test('a renamed group has its new name everywhere, as text', async ({ person }) => {
  const [anna, ben] = await Promise.all([person('Anna'), person('Ben')]);
  const { page } = anna;
  const name = 'Goa <b>2027</b> <img src=x>';
  await createGroup(page, 'Goa', [ben.email]);
  await save(page, await newExpense(page, 'Dinner', '100'));
  const members = await openMembers(page, 'Goa');
  await members.getByRole('button', { name: 'Rename group' }).click();
  const form = page.getByRole('dialog', { name: 'Rename group' });
  await expect(form.getByLabel('Group name')).toHaveValue('Goa');
  await form.getByLabel('Group name').fill(name);
  await expectAccessible(page);
  await form.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText('Group renamed')).toBeVisible();

  // At once, without loading the page again
  await expect(page.getByRole('dialog', { name })).toBeVisible();
  await page.getByRole('dialog', { name }).getByRole('button', { name: 'Close' }).click();
  await expect(page.getByRole('heading', { name, level: 1 })).toBeVisible();
  await page.getByRole('listitem').getByRole('button', { name: /Dinner/ }).click();
  await expect(page.getByRole('dialog', { name: 'Expense', exact: true })).toContainText(name);
  await page.keyboard.press('Escape');
  await page.evaluate(() => { history.pushState(null, '', '/all-groups'); dispatchEvent(new PopStateEvent('popstate')); });
  await expect(page.getByRole('main').getByRole('link', { name })).toBeVisible();
  await expect(page.getByText('Goa', { exact: true })).toHaveCount(0);

  await page.goto('/recent-activity');
  await expect(page.getByText(`You renamed "Goa" to "${name}"`)).toBeVisible();
  await page.goto('/dashboard');
  await expect(page.getByText(name).filter({ visible: true }).first()).toBeVisible(); // in the sidebar on a wide screen

  await openGroup(ben.page, name);
  await expect((await openMembers(ben.page, name)).getByRole('button', { name: 'Leave group' })).toBeVisible();
  await expect(ben.page.getByRole('button', { name: 'Rename group' })).toHaveCount(0);
});

test('remove, leave and delete are refused with open balances and work after settling', async ({ person }) => {
  const [anna, ben, cara] = await Promise.all([person('Anna'), person('Ben'), person('Cara')]);
  await createGroup(anna.page, 'Kerala', [ben.email, cara.email]);
  await openGroup(ben.page, 'Kerala'); // Ben's page is from before the expense
  await save(anna.page, await newExpense(anna.page, 'Boat', '300'));

  await test.step('the server refuses to let Ben leave', async () => {
    const members = await openMembers(ben.page, 'Kerala');
    await members.getByRole('button', { name: 'Leave group' }).click();
    const question = ben.page.getByRole('dialog', { name: 'Leave Kerala?' });
    await expectAccessible(ben.page);
    await question.getByRole('button', { name: 'Leave group' }).click();
    const refusal = ben.page.getByRole('dialog', { name: "You can't leave yet" });
    await expect(refusal).toContainText('You owe ₹100.00 in this group. Settle up first.');
    await expectAccessible(ben.page);
    await refusal.getByRole('button', { name: 'OK' }).click();
  });

  await test.step('Cara can’t leave', async () => {
    await openGroup(cara.page, 'Kerala');
    const members = await openMembers(cara.page, 'Kerala');
    await expect(members.getByRole('button', { name: 'Delete group' })).toBeHidden(); // only for the creator
    await members.getByRole('button', { name: 'Leave group' }).click();
    await expect(cara.page.getByRole('dialog', { name: "You can't leave yet" })).toContainText('You still owe ₹100.00 here. Settle that first.');
  });

  await test.step('Anna can’t remove Ben or delete the group', async () => {
    await openGroup(anna.page, 'Kerala');
    const members = await openMembers(anna.page, 'Kerala');
    await members.getByRole('button', { name: 'Remove Ben' }).click();
    const remove = anna.page.getByRole('dialog', { name: "Ben can't be removed yet" });
    await expect(remove).toContainText('Ben still owes ₹100.00 here. Settle that first.');
    await remove.getByRole('button', { name: 'OK' }).click();
    await members.getByRole('button', { name: 'Delete group' }).click();
    await expect(anna.page.getByRole('dialog', { name: "Kerala can't be deleted yet" })).toContainText(/(Ben and Cara|Cara and Ben) still owe money\. Settle their balances first\./);
  });
  await expectBalances('Kerala', [[anna, 200], [ben, -100], [cara, -100]]); // 300 / 3

  for (const { page } of [ben, cara]) {
    await openGroup(page, 'Kerala');
    const form = await openPayment(page, 'You pay Anna', 'Settle up');
    await expect(form.getByLabel('Amount')).toHaveValue('100.00');
    await expectAccessible(page);
    await form.getByRole('button', { name: 'Record payment' }).click();
    await expect(page.getByText('You paid Anna ₹100.00')).toBeVisible();
  }
  await expectBalances('Kerala', [[anna, 0], [ben, 0], [cara, 0]]);

  await openGroup(cara.page, 'Kerala');
  await (await openMembers(cara.page, 'Kerala')).getByRole('button', { name: 'Leave group' }).click();
  await cara.page.getByRole('dialog', { name: 'Leave Kerala?' }).getByRole('button', { name: 'Leave group' }).click();
  await expect(cara.page.getByText('You left the group')).toBeVisible();

  await openGroup(anna.page, 'Kerala');
  const members = await openMembers(anna.page, 'Kerala');
  await expect(members.getByRole('heading', { name: '2 members' })).toBeVisible();
  await members.getByRole('button', { name: 'Remove Ben' }).click();
  await anna.page.getByRole('dialog', { name: 'Remove Ben?' }).getByRole('button', { name: 'Remove' }).click();
  await expect(anna.page.getByText('Member removed')).toBeVisible();
  await expect(members.getByRole('heading', { name: '1 member' })).toBeVisible();
  await members.getByRole('button', { name: 'Delete group' }).click();
  await anna.page.getByRole('dialog', { name: 'Delete Kerala?' }).getByRole('button', { name: 'Delete group' }).click();
  await expect(anna.page.getByText('Group deleted')).toBeVisible();

  for (const { page } of [anna, ben, cara]) {
    await page.goto('/all-groups');
    await expect(page.getByRole('heading', { name: 'Start with a group' })).toBeVisible();
  }
});

test('a deleted group is in everyone’s activity, and its creator brings it back with everything in it', async ({ person }) => {
  const [anna, ben] = await Promise.all([person('Anna'), person('Ben')]);
  await createGroup(anna.page, 'Goa trip', [ben.email]);
  await save(anna.page, await newExpense(anna.page, 'Dinner', '100'));
  await openGroup(ben.page, 'Goa trip');
  await (await openPayment(ben.page, 'You pay Anna', 'Settle up')).getByRole('button', { name: 'Record payment' }).click();
  await expect(ben.page.getByText('You paid Anna ₹50.00')).toBeVisible();

  await openGroup(anna.page, 'Goa trip');
  await (await openMembers(anna.page, 'Goa trip')).getByRole('button', { name: 'Delete group' }).click();
  const question = anna.page.getByRole('dialog', { name: 'Delete Goa trip?' });
  await expect(question).toContainText('You can restore it from Activity for 30 days.');
  await question.getByRole('button', { name: 'Delete group' }).click();
  await expect(anna.page.getByText('Group deleted')).toBeVisible();

  await ben.page.goto('/recent-activity');
  await expect(ben.page.getByText('Anna deleted the group "Goa trip"')).toBeVisible();
  await expect(ben.page.getByRole('button', { name: 'Restore Goa trip' })).toHaveCount(0);
  await expect(ben.page.getByText('Dinner')).toHaveCount(0);

  await anna.page.goto('/recent-activity');
  await expect(anna.page.getByText('You deleted the group "Goa trip"')).toBeVisible();
  await expect(anna.page.getByText(/Can be restored until/)).toBeVisible();
  await expectAccessible(anna.page);
  await anna.page.getByRole('button', { name: 'Restore Goa trip' }).click();
  await expect(anna.page.getByText('Goa trip is back')).toBeVisible();
  await expect(anna.page.getByText('You restored the group "Goa trip"')).toBeVisible();
  await expect(anna.page.getByRole('button', { name: 'Restore Goa trip' })).toHaveCount(0);

  await expectBalances('Goa trip', [[anna, 0], [ben, 0]]);
  await openGroup(ben.page, 'Goa trip');
  await expect(ben.page.getByRole('listitem').getByRole('button', { name: /Dinner/ })).toBeVisible();
});

test('someone from an earlier group is suggested for a new one', async ({ person }) => {
  const [anna, ben] = await Promise.all([person('Anna'), person('Ben')]);
  const { page } = anna;
  await createGroup(page, 'Goa trip', [ben.email]);
  await page.goto('/all-groups');
  await page.getByRole('main').getByRole('button', { name: 'New group' }).click();
  const form = page.getByRole('dialog', { name: 'New group' });
  await form.getByLabel('Group name').fill('Flat 302');
  await expect(form.getByText('From your other groups')).toHaveCount(0);
  await form.getByLabel('Add people by email').fill('ben');
  await expectAccessible(page);
  await form.getByRole('button', { name: `Add Ben ${ben.email}` }).click();
  await expect(form.getByRole('listitem').filter({ hasText: 'Ben' })).toContainText(ben.email);
  await expectAccessible(page);
  await form.getByRole('button', { name: 'Create group' }).click();
  await expect(page.getByRole('main').getByRole('heading', { level: 1, name: 'Flat 302' })).toBeVisible();

  await ben.page.goto('/all-groups');
  await expect(ben.page.getByRole('main').getByRole('link', { name: /Flat 302/ })).toBeVisible();
});
