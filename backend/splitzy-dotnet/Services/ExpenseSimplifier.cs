using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;

public static class ExpenseSimplifier
{
    /// <summary>
    /// The transfers that settle the balances: repeatedly the largest debtor pays the largest creditor. Equal
    /// balances are taken in the dictionary's order. The input is not changed.
    /// </summary>
    public static List<ExpensesDTO> Simplify(IReadOnlyDictionary<int, decimal> netBalances)
    {
        var result = new List<ExpensesDTO>();

        // Largest amount first, then dictionary order (a PriorityQueue alone leaves ties in no defined order)
        var creditors = new PriorityQueue<(int UserId, decimal Balance, int Order), (decimal, int)>();
        var debtors = new PriorityQueue<(int UserId, decimal Balance, int Order), (decimal, int)>();

        void Enqueue(int userId, decimal balance, int order)
        {
            if (balance > 0)
                creditors.Enqueue((userId, balance, order), (-balance, order));
            else if (balance < 0)
                debtors.Enqueue((userId, balance, order), (balance, order));
        }

        var index = 0;
        foreach (var (userId, balance) in netBalances)
            Enqueue(userId, balance, index++);

        while (creditors.Count > 0 && debtors.Count > 0)
        {
            var creditor = creditors.Dequeue();
            var debtor = debtors.Dequeue();

            // Normalize the amount BEFORE updating balances
            var amount = Helper.Normalize(Math.Min(creditor.Balance, -debtor.Balance));

            // Balances are stored in paise; anything below half a paisa is not a debt (and would never shrink)
            if (amount == 0)
                break;

            Enqueue(creditor.UserId, Helper.Normalize(creditor.Balance - amount), creditor.Order);
            Enqueue(debtor.UserId, Helper.Normalize(debtor.Balance + amount), debtor.Order);

            result.Add(new ExpensesDTO
            {
                FromUser = debtor.UserId,
                ToUser = creditor.UserId,
                Amount = amount  // Already normalized, no need for Math.Round
            });
        }

        return result;
    }
}
