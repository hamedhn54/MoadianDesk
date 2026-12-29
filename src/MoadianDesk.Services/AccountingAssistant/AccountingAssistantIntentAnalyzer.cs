using System.Text.RegularExpressions;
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

/// <summary>Deterministic Persian intent and exact/partial entity recognizer.</summary>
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

        if (ContainsAny(normalized, "قانون", "قانونی", "بخشنامه", "مقررات", "مهلت", "تبصره",
                "آخرین فرصت", "فرصت ارسال", "آخرین روز ارسال", "تا چند روز", "چند روز فرصت",
                "تایید جدول پرداخت", "تایید یا رد", "رد جدول پرداخت", "سامانه مودیان"))
            return new(AccountingAssistantIntentKind.LegalQuestion, normalized);

        var matches = FindPersonMatches(normalized, people ?? []);
        var containsAccountingTask = ContainsAny(normalized, "صورتحساب", "صورت حساب", "فاکتور",
            "مجموع", "جمع", "مبلغ", "مانده", "پرداخت", "دریافت", "تسویه", "خرید", "فروش", "چک", "تخصیص", "اختصاص");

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
                "دریافت", "تخصیص", "اختصاص", "مانده", "چک", "خرید", "فروش", "تسویه"))
            return new(AccountingAssistantIntentKind.AccountingQuestion, normalized);

        return new(AccountingAssistantIntentKind.Unknown, normalized);
    }

    public static bool IsGlobalChecksRequest(string? text)
    {
        var normalized = Normalize(text);
        if (!normalized.Contains("چک", StringComparison.Ordinal)) return false;
        if (ContainsAny(normalized, "همین شرکت", "این شرکت", "شرکت ", "این شخص", "همین شخص")) return false;
        return ContainsAny(normalized, "کل", "همه", "تمام", "سراسری", "بدون فیلتر");
    }

    public static bool IsGlobalFinancialOperationsRequest(string? text)
    {
        var normalized = Normalize(text);
        var hasFinancialOperation = ContainsAny(normalized,
            "چک", "پرداخت", "دریافت", "واریز", "تخصیص", "اختصاص", "عملیات مالی");
        if (!hasFinancialOperation) return false;
        if (ContainsAny(normalized, "همین شرکت", "این شرکت", "شرکت ", "این شخص", "همین شخص")) return false;
        return ContainsAny(normalized, "کل", "همه", "تمام", "سراسری", "بدون فیلتر");
    }

    public static bool ContainsSensitiveIdentifier(string? text) =>
        Regex.IsMatch(Normalize(text), @"(?<!\d)\d(?:\s*\d){9,10}(?!\d)");

    public static bool ContainsLongNumericToken(string? text) =>
        Regex.IsMatch(Normalize(text), @"(?<!\d)\d(?:\s*\d){9,}(?!\d)");

    public static bool IsCheckRegisterQuestion(string? text)
    {
        var normalized = Normalize(text);
        if (!normalized.Contains("چک", StringComparison.Ordinal)) return false;

        var specifiesCheckAsMethod = ContainsAny(normalized, "با چک", "از طریق چک", "به صورت چکی", "به شکل چکی");
        if (specifiesCheckAsMethod) return false;

        return true;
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
            if (name.Length >= 2 &&
                (normalizedText.Equals(name, StringComparison.Ordinal) ||
                 normalizedText.Contains(name, StringComparison.Ordinal) ||
                 name.Contains(normalizedText, StringComparison.Ordinal)))
            {
                scored.Add((person, 1.0));
                continue;
            }

            var identifierMatch = (person.Identifiers ?? [])
                .Select(value => new string((value ?? string.Empty).Where(char.IsDigit).ToArray()))
                .Where(value => value.Length is 10 or 11)
                .Any(value =>
                {
                    var spacedDigitsPattern = string.Join(@"\s*", value.Select(character => Regex.Escape(character.ToString())));
                    return Regex.IsMatch(normalizedText, $@"(?<!\d){spacedDigitsPattern}(?!\d)");
                });
            if (identifierMatch)
                scored.Add((person, 1.25));
        }

        return scored.OrderByDescending(x => x.Score).ThenBy(x => x.Person.DisplayName, StringComparer.Ordinal).ToList();
    }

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
