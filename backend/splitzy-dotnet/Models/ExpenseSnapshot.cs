using System.Text.Json;
using System.Text.Json.Serialization;

namespace splitzy_dotnet.Models
{
    /// <summary>
    /// #281: what an expense was like after an event (for a deletion: before it), stored as JSON in the details of its log.
    /// People are ids only, because of account deletion. An edit also has the old and new value of everything it changed.
    /// </summary>
    public sealed class ExpenseSnapshot
    {
        /// <summary>Raise it when older code would misread the new JSON; it then shows the event without details.</summary>
        private const int Version = 1;

        /// <summary>As <see cref="SplitzyContext.JsonText(string?, string)"/> reads it.</summary>
        public const string CurrentVersion = "1";

        private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            NumberHandling = JsonNumberHandling.Strict
        };

        public int V { get; set; }
        public string Name { get; set; } = null!;
        public decimal Amount { get; set; }
        public ExpenseCategory Category { get; set; }
        public DateTime? Date { get; set; }
        public int PaidBy { get; set; }
        public Dictionary<int, decimal> Payers { get; set; } = null!;
        public Dictionary<int, decimal> Shares { get; set; } = null!;
        /// <summary>The people of the shares as they were saved: jsonb sorts keys, and the Android app's "Equally" depends on the order.</summary>
        public int[] Order { get; set; } = null!;
        public ExpenseChanges? Changes { get; set; }

        public static ExpenseSnapshot Of(Expense expense, IEnumerable<(int UserId, decimal Amount)> payers, IEnumerable<(int UserId, decimal Amount)> shares)
        {
            // Old expenses can have two shares of one person
            var parts = shares.GroupBy(s => s.UserId).Select(s => (UserId: s.Key, Amount: s.Sum(part => part.Amount))).ToList();
            return new()
            {
                V = Version,
                Name = expense.Name,
                Amount = InPaise(expense.Amount),
                Category = expense.Category,
                Date = expense.CreatedAt,
                PaidBy = expense.PaidByUserId,
                Payers = payers.ToDictionary(p => p.UserId, p => InPaise(p.Amount)),
                Shares = parts.ToDictionary(s => s.UserId, s => InPaise(s.Amount)),
                Order = [.. parts.Select(s => s.UserId)]
            };
        }

        /// <summary>900 as 900.00, like the database returns it.</summary>
        private static decimal InPaise(decimal amount) => amount + 0.00m;

        /// <summary>This state, reached by an edit of <paramref name="before"/>.</summary>
        public ExpenseSnapshot After(ExpenseSnapshot before)
        {
            Changes = new()
            {
                Name = before.Name == Name ? null : [before.Name, Name],
                Amount = before.Amount == Amount ? null : [before.Amount, Amount],
                Category = before.Category == Category ? null : [before.Category, Category],
                PaidBy = before.PaidBy == PaidBy ? null : [before.PaidBy, PaidBy],
                Payers = Compare(before.Payers, Payers),
                Shares = Compare(before.Shares, Shares)
            };
            return this;
        }

        private static Dictionary<int, decimal?[]>? Compare(Dictionary<int, decimal> before, Dictionary<int, decimal> after)
        {
            decimal? In(Dictionary<int, decimal> amounts, int id) => amounts.TryGetValue(id, out var amount) ? amount : null;
            var changed = before.Keys.Union(after.Keys).Where(id => In(before, id) != In(after, id)).ToDictionary(id => id, id => new[] { In(before, id), In(after, id) });
            return changed.Count == 0 ? null : changed;
        }

        public string ToJson() => JsonSerializer.Serialize(this, Options);

        /// <summary>Null when there is none, or none that this version understands.</summary>
        public static ExpenseSnapshot? Read(string? json) =>
            Parse<ExpenseSnapshot>(json) is { V: Version, Name: not null, Payers: not null, Shares: not null, Order: not null } found
                && found.Changes?.IsComplete != false && found.Order.Length == found.Shares.Count && found.Order.Distinct().Count() == found.Order.Length && found.Order.All(found.Shares.ContainsKey) ? found : null;

        /// <summary>The changes alone, as <see cref="SplitzyContext.JsonText(string?, string)"/> reads them.</summary>
        public static ExpenseChanges? ReadChanges(string? json) => Parse<ExpenseChanges>(json) is { IsComplete: true } found ? found : null;

        private static T? Parse<T>(string? json) where T : class
        {
            try
            {
                return json == null ? null : JsonSerializer.Deserialize<T>(json, Options);
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    /// <summary>Old and new value of what an edit changed; null for what it didn't. A person's old or new amount is null when they weren't in it.</summary>
    public sealed class ExpenseChanges
    {
        public string[]? Name { get; set; }
        public decimal[]? Amount { get; set; }
        public ExpenseCategory[]? Category { get; set; }
        public int[]? PaidBy { get; set; }
        public Dictionary<int, decimal?[]>? Payers { get; set; }
        public Dictionary<int, decimal?[]>? Shares { get; set; }

        [JsonIgnore]
        public bool IsComplete =>
            (Name is null or { Length: 2 }) && (Amount is null or { Length: 2 }) && (Category is null or { Length: 2 }) && (PaidBy is null or { Length: 2 })
            && ArePairs(Payers) && ArePairs(Shares);

        private static bool ArePairs(Dictionary<int, decimal?[]>? changed) => changed == null || changed.Values.All(pair => pair is { Length: 2 });
    }
}
