using MoadianDesk.Core.Entities;

namespace MoadianDesk.Services.AccountingAssistant;

public enum AccountingAssistantIntentKind
{
    Greeting,
    LegalQuestion,
    PersonOrCompanyOverview,
    FollowUp,
    AccountingQuestion,
    Unknown
}

public sealed record AccountingAssistantIntentResult(
    AccountingAssistantIntentKind Kind,
    string NormalizedText,
    string? MatchedPersonName = null,
    Guid? MatchedPersonId = null,
    IReadOnlyList<string>? CandidateNames = null);

/// <summary>Deterministic Persian intent and fuzzy entity recognizer.</summary>
public static class AccountingAssistantIntentAnalyzer
{
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var chars = value.Trim()
            .Replace('ي', 'ی').Replace('ك', 'ک')
            .Replace('ۀ', 'ه').Replace('ة', 'ه')
            .Replace('أ', 'ا').Replace('إ', 'ا').Replace('ٱ', 'ا')
            .Replace('ؤ', 'و').Replace('ئ', 'ی')
            .Replace('‌', ' ').Replace('\u200c', ' ')
            .Replace('\u200f', ' ').Replace('\u200e', ' ')
            .ToCharArray();

        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] is >= '۰' and <= '۹') chars[i] = (char)('0' + chars[i] - '۰');
            else if (chars[i] is >= '٠' and <= '٩') chars[i] = (char)('0' + chars[i] - '٠');
            else if (char.IsPunctuation(chars[i]) || char.IsSymbol(chars[i])) chars[i] = ' ';
        }

        return string.Join(' ', new string(chars).ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    public static AccountingAssistantIntentResult Analyze(
        string? text,
        IReadOnlyList<AccountingAssistantPerson>? people = null,
        bool hasPreviousTopic = false)
    {
        var normalized = Normalize(text);
        if (normalized.Length == 0)
            return new(AccountingAssistantIntentKind.Unknown, normalized);

        if (IsGreeting(normalized))
            return new(AccountingAssistantIntentKind.Greeting, normalized);

        if (ContainsAny(normalized, "قانون", "بخشنامه", "مقررات", "مهلت", "تبصره",
                "تایید جدول پرداخت", "تایید یا رد", "رد جدول پرداخت", "سامانه مودیان"))
            return new(AccountingAssistantIntentKind.LegalQuestion, normalized);

        var matches = FindPersonMatches(normalized, people ?? []);
        var containsAccountingTask = ContainsAny(normalized, "صورتحساب", "صورت حساب", "فاکتور",
            "مجموع", "جمع", "مبلغ", "مانده", "پرداخت", "دریافت", "تسویه", "خرید", "فروش");

        // If several candidates exist, ask the user only when their scores are close.
        // Otherwise select the clearly strongest match instead of dropping the result.
        if (matches.Count > 0 &&
            (matches.Count == 1 || matches[0].Score - matches[1].Score >= 0.18))
        {
            var matched = matches[0].Person;
            return new(containsAccountingTask ? AccountingAssistantIntentKind.AccountingQuestion :
                    AccountingAssistantIntentKind.PersonOrCompanyOverview,
                normalized, matched.DisplayName, matched.Id, [matched.DisplayName]);
        }

        if (matches.Count > 1 && matches[0].Score - matches[1].Score < 0.18)
            return new(AccountingAssistantIntentKind.PersonOrCompanyOverview, normalized,
                CandidateNames: matches.Take(6).Select(x => x.Person.DisplayName).Distinct().ToArray());

        if (hasPreviousTopic && IsFollowUp(normalized))
            return new(AccountingAssistantIntentKind.FollowUp, normalized);

        if (ContainsAny(normalized, "صورتحساب", "صورت حساب", "فاکتور", "پرداخت",
                "دریافت", "تخصیص", "مانده", "چک", "خرید", "فروش", "تسویه"))
            return new(AccountingAssistantIntentKind.AccountingQuestion, normalized);

        return new(AccountingAssistantIntentKind.Unknown, normalized);
    }

    public static IReadOnlyList<AccountingAssistantPerson> FindPersonCandidates(
        string? text, IReadOnlyList<AccountingAssistantPerson> people) =>
        FindPersonMatches(Normalize(text), people)
            .Take(6).Select(x => x.Person).ToList();

    private static List<(AccountingAssistantPerson Person, double Score)> FindPersonMatches(
        string normalizedText, IReadOnlyList<AccountingAssistantPerson> people)
    {
        if (string.IsNullOrWhiteSpace(normalizedText)) return [];

        var scored = new List<(AccountingAssistantPerson Person, double Score)>();

        // First pass: full-name and contiguous partial-name matching. Do this before
        // removing conversational/noise words so names such as "شرکت پارس" remain matchable.
        foreach (var person in people)
        {
            var name = Normalize(person.DisplayName);
            if (name.Length < 2) continue;

            if (normalizedText.Equals(name, StringComparison.Ordinal) ||
                normalizedText.Contains(name, StringComparison.Ordinal) ||
                name.Contains(normalizedText, StringComparison.Ordinal))
            {
                scored.Add((person, 1.0));
            }
        }

        if (scored.Count > 0)
            return scored.OrderBy(x => x.Person.DisplayName, StringComparer.Ordinal).ToList();

        // Second pass: typo-tolerant token matching.
        var queryTokens = normalizedText.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => !IsNoise(t)).ToArray();
        if (queryTokens.Length == 0) return [];

        foreach (var person in people)
        {
            var nameTokens = Normalize(person.DisplayName)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(t => !IsNoise(t)).ToArray();
            if (nameTokens.Length == 0) continue;

            var matched = 0;
            foreach (var nameToken in nameTokens)
            {
                var best = queryTokens.Max(q => TokenSimilarity(nameToken, q));
                if (best >= 0.55) matched++;
            }

            var coverage = (double)matched / nameTokens.Length;
            if (matched > 0 && coverage >= 0.30)
            {
                var queryCoverage = (double)Math.Min(matched, queryTokens.Length) /
                    Math.Max(1, Math.Min(nameTokens.Length, queryTokens.Length));
                scored.Add((person, Math.Min(1, coverage * 0.75 + queryCoverage * 0.25)));
            }
        }

        return scored.OrderByDescending(x => x.Score)
            .ThenByDescending(x => Normalize(x.Person.DisplayName).Length)
            .ToList();
    }

    private static double TokenSimilarity(string left, string right)
    {
        if (left == right) return 1;
        if (left.StartsWith(right, StringComparison.Ordinal) || right.StartsWith(left, StringComparison.Ordinal))
            return (double)Math.Min(left.Length, right.Length) / Math.Max(left.Length, right.Length);
        if (Math.Min(left.Length, right.Length) < 3) return 0;
        var distance = DamerauLevenshtein(left, right);
        return 1.0 - (double)distance / Math.Max(left.Length, right.Length);
    }

    // Damerau-Levenshtein also treats one adjacent-character transposition as
    // a single typo (e.g. "پرینا" versus "پرنیا").
    private static int DamerauLevenshtein(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;

        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(
                    Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1),
                    d[i - 1, j - 1] + cost);

                if (i > 1 && j > 1 &&
                    a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + cost);
                }
            }
        }

        return d[a.Length, b.Length];
    }

    private static int Levenshtein(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var previous = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var old = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1),
                    previous + (a[i - 1] == b[j - 1] ? 0 : 1));
                previous = old;
            }
        }
        return row[b.Length];
    }

    private static bool IsNoise(string token) =>
        token is "شرکت" or "مجموع" or "جمع" or "صورتحساب" or "صورت" or "حساب" or
            "فاکتور" or "مشتری" or "تامین" or "تامینکننده" or "فروشنده" or "فروش" or "خرید" or
            "مبلغ" or "مانده" or "تسویه" or "سامانه" or "بگو" or "بده" or "حسابکن" or "چقدر" or
            "است" or "را" or "از" or "برای" or "این" or "همین" or "اون" or "آن" or "چه" or "چند";

    private static bool IsGreeting(string text) =>
        text is "سلام" or "سلام خوبی" or "سلام خوبید" or "درود" or "صبح بخیر" or
            "عصر بخیر" or "شب بخیر" or "خسته نباشی" or "خسته نباشید" or
            "چه خبر" or "حالت چطوره" or "خوبی";

    private static bool IsFollowUp(string text) =>
        ContainsAny(text, "جمعش", "مجموعش", "همین شرکت", "این شرکت", "این شخص",
            "همون", "همان", "فقط فروش", "فقط خرید", "جزئیاتش", "بیشتر توضیح بده",
            "حالا", "پس", "اگر تایید شود", "اگه تایید بشه", "مانده اش", "چندتا",
            "چند مورد", "چقدر بدهی", "بدهی این", "وضعیتش", "اطلاعات بیشتر");

    private static bool ContainsAny(string value, params string[] terms) =>
        terms.Any(term => value.Contains(Normalize(term), StringComparison.Ordinal));
}
