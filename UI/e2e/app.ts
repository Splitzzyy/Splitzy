import { expect, Person } from './fixtures';
import { Locator, Page } from '@playwright/test';

export const rupees = (amount: number) =>
  '₹' + new Intl.NumberFormat('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(amount);

/** From the groups page. It ends on the page of the new group. */
export async function createGroup(page: Page, name: string, emails: string[], currency = 'INR'): Promise<void> {
  await page.goto('/all-groups');
  await page.getByRole('main').getByRole('button', { name: /^(New|Create a) group$/ }).click();
  const form = page.getByRole('dialog', { name: 'New group' });
  await form.getByLabel('Group name').fill(name);
  await form.getByLabel('Currency').selectOption(currency);
  for (const email of emails) {
    await form.getByLabel('Add people by email').fill(email);
    await form.getByRole('button', { name: 'Add', exact: true }).click();
  }
  await form.getByRole('button', { name: 'Create group' }).click();
  await expect(page.getByRole('heading', { name, level: 1 })).toBeVisible();
}

/** Through the calendar of the expense form, e.g. '2024-02-29' */
export async function pickDate(form: Locator, date: string): Promise<void> {
  const [year, month, day] = date.split('-').map(Number);
  await form.getByRole('button', { name: /^Date, / }).click();
  const calendar = form.getByRole('dialog', { name: 'Choose the date' });
  await calendar.getByLabel('Year', { exact: true }).selectOption(String(year));
  await calendar.getByLabel('Month', { exact: true }).selectOption(String(month - 1));
  await calendar.getByRole('grid').getByText(String(day), { exact: true }).click();
  await expect(calendar).toBeHidden();
}

export async function openGroup(page: Page, name: string): Promise<void> {
  await page.goto('/all-groups');
  await page.getByRole('main').getByRole('link', { name }).click();
  await expect(page.getByRole('heading', { name, level: 1 })).toBeVisible();
}

/** On the group page: the open form for a new expense, with the amount and what it was for. */
export async function newExpense(page: Page, name: string, amount: string): Promise<Locator> {
  await page.getByRole('main').getByRole('button', { name: /^add (an )?expense$/i }).click();
  const form = page.getByRole('dialog', { name: 'Add expense' });
  await form.getByLabel('Amount', { exact: true }).fill(amount);
  await form.getByLabel('What was it for?').fill(name);
  return form;
}

export async function save(page: Page, form: Locator): Promise<void> {
  await form.getByRole('button', { name: 'Add expense' }).click();
  await expect(form).toBeHidden();
  await expect(page.getByText('Expense added').last()).toBeVisible();
}

/** On the group page */
export async function openMembers(page: Page, group: string): Promise<Locator> {
  await page.getByRole('main').getByRole('button', { name: 'Group details' }).click();
  return page.getByRole('dialog', { name: group });
}

/** On the group page: next to each other on a wide screen, tabs on a phone */
export async function section(page: Page, name: 'Expenses' | 'Balances' | 'Spending'): Promise<Locator> {
  if (page.viewportSize()!.width < 1024) await page.getByRole('group', { name: 'Show' }).getByRole('button', { name }).click();
  return page.getByRole('region', { name });
}

/** On the group page: the form for one line of the balances, like "Ben pays you" */
export async function openPayment(page: Page, line: string, button: 'Settle up' | 'Got paid' | 'Record payment'): Promise<Locator> {
  await (await section(page, 'Balances')).getByRole('listitem').filter({ hasText: line }).getByRole('button', { name: button }).click();
  return page.getByRole('dialog', { name: /^(Settle up|Record payment)$/ });
}

/** Every member of the group looks at their own balance on the groups page. Together they are 0. */
export async function expectBalances(group: string, expected: [Person, number][]): Promise<void> {
  const shown = await Promise.all(expected.map(async ([{ page }, balance]) => {
    await page.goto('/all-groups');
    const card = page.getByRole('main').getByRole('link', { name: group });
    await expect(card).toContainText(`${expected.length} members`);
    await expect(card).toContainText(balance > 0 ? `You get ${rupees(balance)}` : balance < 0 ? `You owe ${rupees(-balance)}` : 'Settled', { useInnerText: true });
    const [, word, amount] = /You (get|owe)\s+₹([\d,.]+)/.exec(await card.innerText()) ?? [];
    return word ? Math.round(Number(amount.replaceAll(',', '')) * 100) * (word === 'get' ? 1 : -1) : 0;
  }));
  expect(shown.reduce((sum, paise) => sum + paise, 0)).toBe(0);
}
