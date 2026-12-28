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

/// <summary>
/// Deterministic intent and entity recognizer. This is deliberately model-free:
/// it classifies conversational turns and resolves exact person/company mentions
/// against the current company's own records.
/// </summary>
public static class AccountingAssistantIntentAnalyzer
{
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        var chars = value.Trim()
            .Replace('ي', 'ی').Replace('ك', 'ک')
            .Replace('ۀ', 'ه').Replace('ة', 'ه')
            .Replace('أ', 'ا').Replace('إ', 'ا').Replace('ٱ', 'ا')
            .Replace('\u200c', ' ')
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

        var matches = (people ?? [])
            .Where(p => Normalize(p.DisplayName).Length >= 2 &&
                        (normalized == Normalize(p.DisplayName) ||
                         normalized == "شرکت " + Normalize(p.DisplayName) ||
                         normalized == "اقای " + Normalize(p.DisplayName) ||
                         normalized == "خانم " + Normalize(p.DisplayName)))
            .OrderByDescending(p => Normalize(p.DisplayName).Length)
            .ToList();

        if (matches.Count == 1)
            return new(AccountingAssistantIntentKind.PersonOrCompanyOverview, normalized,
                matches[0].DisplayName, matches[0].Id, [matches[0].DisplayName]);

        if (matches.Count > 1)
            return new(AccountingAssistantIntentKind.PersonOrCompanyOverview, normalized,
                CandidateNames: matches.Select(x => x.DisplayName).Distinct().ToArray());

        if (ContainsAny(normalized, "قانون", "بخشنامه", "مقررات", "مهلت", "تبصره",
                "تایید جدول پرداخت", "تایید یا رد", "رد جدول پرداخت", "سامانه مودیان"))
            return new(AccountingAssistantIntentKind.LegalQuestion, normalized);

        if (hasPreviousTopic && IsFollowUp(normalized))
            return new(AccountingAssistantIntentKind.FollowUp, normalized);

        if (ContainsAny(normalized, "صورتحساب", "صورت حساب", "فاکتور", "پرداخت",
                "دریافت", "تخصیص", "مانده", "چک", "خرید", "فروش", "تسویه"))
            return new(AccountingAssistantIntentKind.AccountingQuestion, normalized);

        return new(AccountingAssistantIntentKind.Unknown, normalized);
    }

    private static bool IsGreeting(string text) =>
        text is "سلام" or "سلام خوبی" or "سلام خوبید" or "درود" or "صبح بخیر" or
            "عصر بخیر" or "شب بخیر" or "خسته نباشی" or "خسته نباشید" or
            "چه خبر" or "حالت چطوره" or "خوبی";

    private static bool IsFollowUp(string text) =>
        ContainsAny(text, "جمعش", "مجموعش", "همین شرکت", "این شرکت", "این شخص",
            "همون", "همان", "فقط فروش", "فقط خرید", "جزئیاتش", "بیشتر توضیح بده",
            "حالا", "پس", "اگر تایید شود", "اگه تایید بشه", "مانده اش");

    private static bool ContainsAny(string value, params string[] terms) =>
        terms.Any(term => value.Contains(Normalize(term), StringComparison.Ordinal));
}
