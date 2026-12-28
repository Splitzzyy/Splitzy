import { expensesCsv, ExportedExpense } from './expenses-csv.util';

const expense = (values: Partial<ExportedExpense>): ExportedExpense =>
  ({ createdAt: '2026-12-15T10:00:00', name: 'Chai', amount: 100, paidBy: 'Ann', payerCount: 1, youOwe: 0, youLent: 50, ...values });
const row = (values: Partial<ExportedExpense>) => expensesCsv([expense(values)]).split('\n').slice(1).join('\n');

describe('expensesCsv', () => {
  it('starts with a UTF-8 byte order mark, so Excel reads other letters correctly', async () => {
    const bytes = new Uint8Array(await new Blob([expensesCsv([expense({ paidBy: 'Ānanya' })])]).arrayBuffer());
    expect(Array.from(bytes.slice(0, 3))).toEqual([0xEF, 0xBB, 0xBF]);
    expect(new TextDecoder().decode(bytes)).toContain('"Ānanya"');
  });

  it('has the columns and rows it always had, one per expense', () => {
    expect(expensesCsv([expense({}), expense({ name: 'Fuel', amount: 1140.5, youOwe: 285, youLent: 0 })])).toBe(
      '\uFEFFDate,Expense Name,Amount,Paid By,You Owe,You Lent\n15/12/2026,"Chai",100,"Ann",0,50\n15/12/2026,"Fuel",1140.5,"Ann",285,0');
  });

  it('takes the day in India', () => {
    expect(row({ createdAt: '2026-12-15T20:00:00' })).toMatch(/^16\/12\/2026,/);
  });

  it('has the date of the expense, as it is', () => {
    expect(row({ expenseDate: '2025-03-01' })).toMatch(/^1\/3\/2025,/);
    expect(row({ expenseDate: '2025-12-31', createdAt: '2026-01-01T20:00:00' })).toMatch(/^31\/12\/2025,/);
  });

  it('leaves the date empty when the API has none', () => {
    expect(row({ createdAt: null! })).toMatch(/^,"Chai"/);
  });

  it('reads times with a Z or an offset too', () => {
    expect(row({ createdAt: '2026-12-15T20:00:00Z' })).toMatch(/^16\/12\/2026,/);
    expect(row({ createdAt: '2026-12-15T20:00:00+05:30' })).toMatch(/^15\/12\/2026,/);
  });

  it('names the primary payer and how many others paid, also with an API without payerCount', () => {
    expect(row({ paidBy: 'Alice Smith', payerCount: 3 })).toContain(',"Alice Smith +2",');
    expect(row({ paidBy: 'Alice Smith', payerCount: undefined })).toContain(',"Alice Smith",');
  });

  it('keeps quotes, commas, line breaks, ₹ and negative amounts as they are', () => {
    expect(row({ name: 'Tea "masala", 2 cups\nat ₹20', amount: -100.5 })).toBe('15/12/2026,"Tea ""masala"", 2 cups\nat ₹20",-100.5,"Ann",0,50');
    expect(row({ name: 'Rent = 5 - 2 @ home' })).toContain('"Rent = 5 - 2 @ home"');
  });

  for (const start of ['=', '+', '-', '@', ' =', '\t=', '\r=', '\n=', '＝']) {
    it(`writes a name that starts with ${JSON.stringify(start)} as text, not as a formula`, () => {
      const name = `${start}HYPERLINK("x")`;
      const quoted = `"'${start}HYPERLINK(""x"")"`;
      expect(row({ name, paidBy: name })).toBe(`15/12/2026,${quoted},100,${quoted},0,50`);
    });
  }

  it('survives missing texts', () => {
    expect(row({ name: null!, paidBy: null! })).toBe('15/12/2026,"",100,"",0,50');
  });
});
