using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;

public static class ExpenseSimplifier
{
    public static List<ExpensesDTO> Simplify(Dictionary<int, decimal> netBalances)
    {
        var result = new List<ExpensesDTO>();

        while (true)
        {
            var creditor = netBalances
                .Where(x => x.Value > 0)
                .OrderByDescending(x => x.Value)
                .FirstOrDefault();

            var debtor = netBalances
                .Where(x => x.Value < 0)
                .OrderBy(x => x.Value)
                .FirstOrDefault();

            if (creditor.Key == 0 || debtor.Key == 0)
                break;

            var amount = Math.Min(creditor.Value, -debtor.Value);

            // Normalize the amount BEFORE updating balances
            amount = Helper.Normalize(amount);

            // Balances are stored in paise; anything below half a paisa is not a debt (and would never shrink)
            if (amount == 0)
                break;

            netBalances[creditor.Key] = Helper.Normalize(netBalances[creditor.Key] - amount);
            netBalances[debtor.Key] = Helper.Normalize(netBalances[debtor.Key] + amount);

            result.Add(new ExpensesDTO
            {
                FromUser = debtor.Key,
                ToUser = creditor.Key,
                Amount = amount  // Already normalized, no need for Math.Round
            });
        }

        return result;
    }
}
