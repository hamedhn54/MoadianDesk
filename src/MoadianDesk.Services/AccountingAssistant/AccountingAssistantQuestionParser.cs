using System.Text.RegularExpressions;
using MoadianDesk.Core.Entities;

namespace MoadianDesk.Services.AccountingAssistant;

public enum AccountingAssistantMetric
{
    InvoiceCount,
    TotalAmount,
    AmountBreakdown,
    BaseAmount,
    VatAmount,
    SystemSettlementBalance,
    InternalBalance
}

public enum AccountingAssistantStatusScope
{
    Definitive,
    AwaitingResponse,
    Rejected,
    Voided,
    Other,
    All
}

public enum AccountingAssistantClarification
{
    None,
    Person,
    Metric,
    Status,
    Direction
}

public sealed record AccountingAssistantPerson(Guid Id, string DisplayName, IReadOnlyList<PersonRoleType> Roles, IReadOnlyList<string>? Identifiers = null);

public sealed record AccountingAssistantParseResult(
    bool IsInvoiceTotalIntent,
    AccountingAssistantClarification Clarification,
    string Prompt,
    IReadOnlyList<AccountingAssistantPerson> PersonCandidates,
    AccountingAssistantPerson? Person,
    InvoiceDirection? Direction,
    AccountingAssistantMetric? Metric,
    AccountingAssistantStatusScope? StatusScope,
    string? Error = null,
    AccountingAssistantDateRange? DateRange = null,
    AccountingAssistantDateComparison? ComparisonRange = null);

/// <summary>
/// Deterministic Persian question parser for the first, read-only accounting assistant pilot.
/// It deliberately asks instead of guessing when a material query dimension is missing.
/// </summary>
public static class AccountingAssistantQuestionParser
{
    public static string Normalize(string value)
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

    public static AccountingAssistantParseResult Parse(
        string question,
        IReadOnlyList<AccountingAssistantPerson> people,
        Guid? selectedPersonId = null,
        AccountingAssistantConversationFilters? previousFilters = null)
    {
        var normalized = Normalize(question);
        var sumIntent = ContainsAny(normalized, "مجموع", "جمع", "کل", "روی هم", "چقدر", "تعداد", "چند", "مبلغ", "مالیات", "تفکیک", "مقایسه", "رشد", "تغییر", "نسبت به", "حساب کن", "محاسبه کن") ||
            (selectedPersonId.HasValue && ContainsAny(normalized,
                "مانده", "چند", "تعداد", "فروش", "خرید", "پرداخت", "دریافت", "تسویه",
                "تایید شده", "تأیید شده", "تاییدشده", "تأییدشده", "تایید نشده", "در انتظار واکنش",
                "رد شده", "باطل", "همه وضعیت", "ماه", "سال", "فصل", "تاریخ", "فقط", "همین گزارش",
                "جزئیات", "ریز", "فهرست", "لیست", "بیشتر", "وضعیتش", "بدون محدودیت زمانی",
                "بدون فیلتر زمانی", "همه تاریخ", "از ابتدا"));
        // When the conversation already has a selected person, allow follow-up questions
        // to omit the words invoice/factor and inherit that entity from the active context.
        var invoiceIntent = ContainsAny(normalized, "فاکتور", "صورتحساب", "صورت حساب", "فاکتور فروش", "فاکتور خرید") ||
            (selectedPersonId.HasValue && sumIntent);
        if (!invoiceIntent || !sumIntent)
            return Result(false, AccountingAssistantClarification.None,
                "این درخواست در حال حاضر به‌عنوان پرس‌وجوی جمع صورتحساب تشخیص داده نشد.",
                [], null, null, null, null, "نوع پرس‌وجو هنوز پشتیبانی نمی‌شود.");

        var matched = selectedPersonId.HasValue
            ? people.Where(p => p.Id == selectedPersonId.Value).ToList()
            : people
                .Where(p => Normalize(p.DisplayName).Length >= 3 &&
                            normalized.Contains(Normalize(p.DisplayName), StringComparison.Ordinal))
                .OrderByDescending(p => Normalize(p.DisplayName).Length)
                .ToList();

        if (matched.Count == 0)
            return Result(true, AccountingAssistantClarification.Person,
                "نام مشتری یا تأمین‌کننده را دقیقاً وارد کن تا پرونده درست انتخاب شود.",
                [], null, null, null, null);

        var distinctMatched = matched
            .Where(p => !matched.Any(other => other.Id != p.Id &&
                Normalize(other.DisplayName).Length > Normalize(p.DisplayName).Length &&
                Normalize(other.DisplayName).Contains(Normalize(p.DisplayName), StringComparison.Ordinal)))
            .ToList();

        if (distinctMatched.Count > 1)
            return Result(true, AccountingAssistantClarification.Person,
                "چند شخص با این عبارت تطبیق دارند. پرونده موردنظر را انتخاب کن.",
                distinctMatched, null, null, null, null);

        var person = distinctMatched[0];
        var mentionsPurchase = ContainsAny(normalized, "خرید", "تامین کننده", "تأمین کننده", "فروشنده");
        var mentionsSales = ContainsAny(normalized, "فروش", "مشتری", "خریدار");
        var direction = ParseDirection(normalized) ?? previousFilters?.InvoiceDirection;
        if (mentionsPurchase && mentionsSales)
            return Result(true, AccountingAssistantClarification.Direction,
                "در سؤال هم به خرید و هم فروش اشاره شده است. فقط یکی را انتخاب کن تا جمع اشتباه نشود.",
                [person], person, null, ParseMetric(normalized), ParseStatus(normalized));
        if (direction is null)
        {
            var hasCustomer = person.Roles.Contains(PersonRoleType.Customer);
            var hasSupplier = person.Roles.Contains(PersonRoleType.Supplier);
            if (hasCustomer && hasSupplier)
                return Result(true, AccountingAssistantClarification.Direction,
                    "این شخص هم نقش مشتری و هم تأمین‌کننده دارد. منظور صورتحساب‌های فروش است یا خرید؟",
                    [person], person, null, ParseMetric(normalized), ParseStatus(normalized));
            direction = hasCustomer ? InvoiceDirection.Sales : hasSupplier ? InvoiceDirection.Purchase : null;
        }

        var metric = ParseMetric(normalized) ?? previousFilters?.Metric;
        if (metric is null)
            return Result(true, AccountingAssistantClarification.Metric,
                "منظورت کدام مبلغ است؟ «مبلغ کل صورتحساب»، «مانده تسویه سامانه» یا «مانده داخلی ثبت‌شده»؟",
                [person], person, direction, null, ParseStatus(normalized));

        var status = ParseStatus(normalized) ?? previousFilters?.InvoiceStatus;
        if (status is null)
            return Result(true, AccountingAssistantClarification.Status,
                "صورتحساب‌های کدام وضعیت را جمع کنم؟ «تأییدشده و قطعی»، «در انتظار واکنش»، «ردشده»، «باطل‌شده»، «سایر تأییدنشده» یا «همه وضعیت‌ها»؟",
                [person], person, direction, metric, null);

        if (direction is null)
            return Result(true, AccountingAssistantClarification.Direction,
                "مشخص کن منظور صورتحساب‌های خرید است یا فروش.",
                [person], person, null, metric, status);

        var comparisonRange = PersianDateRangeParser.ParseComparison(question);
        if (comparisonRange is null &&
            PersianDateRangeParser.ContainsComparisonIntent(question) &&
            PersianDateRangeParser.ContainsDateFilter(question))
        {
            return Result(true, AccountingAssistantClarification.None,
                "این نوع مقایسه را به‌صورت خودکار تشخیص ندادم. فعلاً مقایسه «ماه جاری با ماه قبل»، «فصل جاری با فصل قبل» و «سال جاری با سال گذشته» پشتیبانی می‌شود. مقایسه سفارشی دو بازه دیگر هنوز پشتیبانی نمی‌شود؛ فعلاً هر دوره را جداگانه گزارش بگیر.",
                [person], person, direction, metric, status, "بازه مقایسه پشتیبانی نمی‌شود.");
        }
        AccountingAssistantDateRange? dateRange = comparisonRange?.CurrentPeriod;
        var clearsDateFilter = ContainsAny(normalized, "کل سوابق", "همه تاریخ ها", "همه تاریخ‌ها",
            "بدون محدودیت زمانی", "بدون فیلتر زمانی", "از ابتدا");
        if (comparisonRange is null && PersianDateRangeParser.ContainsDateFilter(question))
        {
            dateRange = PersianDateRangeParser.Parse(question);
            if (dateRange is null)
                return Result(true, AccountingAssistantClarification.None,
                    "بازه زمانی را به‌طور معتبر تشخیص ندادم. تاریخ را به شکل ۱۴۰۵/۰۱/۰۱ تا ۱۴۰۵/۰۱/۳۱ یا با عبارتی مثل «ماه قبل» و «فصل دوم ۱۴۰۵» مشخص کن.",
                    [person], person, direction, metric, status, "بازه زمانی نامعتبر یا پشتیبانی‌نشده است.");
        }
        else if (comparisonRange is null && !clearsDateFilter && previousFilters?.FromDate is DateOnly previousFrom &&
                 previousFilters.ToDate is DateOnly previousTo)
        {
            dateRange = new AccountingAssistantDateRange(previousFrom, previousTo);
        }

        return Result(true, AccountingAssistantClarification.None, string.Empty,
            [person], person, direction, metric, status,
            dateRange: dateRange, comparisonRange: comparisonRange);
    }

    public static bool MatchesStatus(Invoice invoice, AccountingAssistantStatusScope scope) => scope switch
    {
        AccountingAssistantStatusScope.Definitive =>
            invoice.IsEligibleForDefinitiveBalance && !invoice.IsRejected && !invoice.IsVoided && !invoice.IsAwaitingResponse,
        AccountingAssistantStatusScope.AwaitingResponse => invoice.IsAwaitingResponse && !invoice.IsRejected && !invoice.IsVoided,
        AccountingAssistantStatusScope.Rejected => invoice.IsRejected && !invoice.IsVoided,
        AccountingAssistantStatusScope.Voided => invoice.IsVoided,
        AccountingAssistantStatusScope.Other =>
            !invoice.IsEligibleForDefinitiveBalance && !invoice.IsRejected && !invoice.IsVoided && !invoice.IsAwaitingResponse,
        AccountingAssistantStatusScope.All => true,
        _ => false
    };

    private static AccountingAssistantMetric? ParseMetric(string text)
    {
        if (ContainsAny(text, "تعداد صورتحساب", "تعداد فاکتور", "چند صورتحساب", "چند فاکتور"))
            return AccountingAssistantMetric.InvoiceCount;
        if (ContainsAny(text, "تفکیک مبلغ", "تفکیک مبالغ", "تفکیک پایه و مالیات",
                "مبلغ پایه و ارزش افزوده", "مبلغ پایه و مالیات", "پایه و مالیات بر ارزش افزوده"))
            return AccountingAssistantMetric.AmountBreakdown;
        if (ContainsAny(text, "مانده تسویه", "مانده سامانه", "مانده سیستمی")) return AccountingAssistantMetric.SystemSettlementBalance;
        if (ContainsAny(text, "مانده داخلی", "مانده ثبت شده", "مانده ثبت‌شده", "مانده برنامه")) return AccountingAssistantMetric.InternalBalance;
        if (ContainsAny(text, "مبلغ پایه", "مبلغ بدون مالیات", "اصل مبلغ", "مبلغ کالا و خدمات")) return AccountingAssistantMetric.BaseAmount;
        if (ContainsAny(text, "مالیات ارزش افزوده", "مالیات بر ارزش افزوده", "مبلغ ارزش افزوده", "ارزش افزوده")) return AccountingAssistantMetric.VatAmount;
        if (ContainsAny(text, "مبلغ کل", "جمع مبلغ کل", "ارزش کل", "مبلغ صورتحساب")) return AccountingAssistantMetric.TotalAmount;
        return null;
    }

    private static AccountingAssistantStatusScope? ParseStatus(string text)
    {
        if (ContainsAny(text, "همه وضعیت", "تمام وضعیت", "هر وضعیتی", "همه فاکتورها", "همه صورتحساب")) return AccountingAssistantStatusScope.All;
        if (ContainsAny(text, "در انتظار واکنش", "انتظار واکنش", "منتظر واکنش")) return AccountingAssistantStatusScope.AwaitingResponse;
        if (ContainsAny(text, "رد شده", "ردشده", "مردود")) return AccountingAssistantStatusScope.Rejected;
        if (ContainsAny(text, "باطل", "ابطال شده", "ابطالی")) return AccountingAssistantStatusScope.Voided;
        if (ContainsAny(text, "تایید شده", "تأیید شده", "تاییدشده", "تأییدشده", "تایید سیستمی", "تأیید سیستمی", "قطعی", "مجاز برای مانده قطعی"))
            return AccountingAssistantStatusScope.Definitive;
        if (ContainsAny(text, "تایید نشده", "تأیید نشده", "سایر وضعیت", "نامشخص", "غیرقطعی", "تاییدنشده"))
            return AccountingAssistantStatusScope.Other;
        return null;
    }

    private static InvoiceDirection? ParseDirection(string text)
    {
        var purchase = ContainsAny(text, "خرید", "تامین کننده", "تأمین کننده", "فروشنده");
        var sales = ContainsAny(text, "فروش", "مشتری", "خریدار");
        if (purchase == sales) return null;
        return purchase ? InvoiceDirection.Purchase : InvoiceDirection.Sales;
    }

    private static bool ContainsAny(string value, params string[] terms) =>
        terms.Any(term => value.Contains(Normalize(term), StringComparison.Ordinal));

    private static AccountingAssistantParseResult Result(
        bool intent, AccountingAssistantClarification clarification, string prompt,
        IReadOnlyList<AccountingAssistantPerson> candidates, AccountingAssistantPerson? person,
        InvoiceDirection? direction, AccountingAssistantMetric? metric,
        AccountingAssistantStatusScope? status, string? error = null,
        AccountingAssistantDateRange? dateRange = null,
        AccountingAssistantDateComparison? comparisonRange = null) =>
        new(intent, clarification, prompt, candidates, person, direction, metric, status, error, dateRange, comparisonRange);
}
