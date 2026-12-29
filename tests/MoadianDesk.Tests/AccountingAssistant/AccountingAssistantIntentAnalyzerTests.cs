using Xunit;
using MoadianDesk.Core.Entities;
using MoadianDesk.Services.AccountingAssistant;

namespace MoadianDesk.Tests.AccountingAssistant;

public sealed class AccountingAssistantIntentAnalyzerTests
{
    private static readonly IReadOnlyList<AccountingAssistantPerson> People =
    [
        new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "شرکت پارس", [PersonRoleType.Customer]),
        new(Guid.Parse("22222222-2222-2222-2222-222222222222"), "شرکت آریا", [PersonRoleType.Supplier]),
        new(Guid.Parse("33333333-3333-3333-3333-333333333333"), "پایون پلیمر پرنیا", [PersonRoleType.Supplier]),
        new(Guid.Parse("44444444-4444-4444-4444-444444444444"), "پایون تجارت پارس", [PersonRoleType.Customer])
    ];

    [Theory]
    [InlineData("سلام", AccountingAssistantIntentKind.Greeting)]
    [InlineData("خوبی؟", AccountingAssistantIntentKind.Greeting)]
    [InlineData("سلام، خوبی؟", AccountingAssistantIntentKind.Greeting)]
    [InlineData("صبح بخیر", AccountingAssistantIntentKind.Greeting)]
    [InlineData("قانون مهلت تایید جدول پرداخت چیست؟", AccountingAssistantIntentKind.LegalQuestion)]
    [InlineData("امروز آخرین فرصت برای ارسال صورتحساب چه تاریخی است؟", AccountingAssistantIntentKind.LegalQuestion)]
    [InlineData("مهلت ارسال صورتحساب تا چند روز بعد از صدور است؟", AccountingAssistantIntentKind.LegalQuestion)]
    [InlineData("مجموع صورتحساب‌های فروش را حساب کن", AccountingAssistantIntentKind.AccountingQuestion)]
    public void Analyze_ClassifiesCommonTurns(string text, AccountingAssistantIntentKind expected)
    {
        var result = AccountingAssistantIntentAnalyzer.Analyze(text, People);
        Assert.Equal(expected, result.Kind);
    }

    [Theory]
    [InlineData("وضعیت چک‌های شرکت پارس را بگو", AccountingAssistantIntentKind.AccountingQuestion)]
    [InlineData("گزارش تخصیص‌های شرکت پارس", AccountingAssistantIntentKind.AccountingQuestion)]
    [InlineData("گزارش اختصاص پرداخت به صورتحساب شرکت پارس", AccountingAssistantIntentKind.AccountingQuestion)]
    public void Analyze_ClassifiesFinancialOperationsQuestions(string text, AccountingAssistantIntentKind expected)
    {
        var result = AccountingAssistantIntentAnalyzer.Analyze(text, People);
        Assert.Equal(expected, result.Kind);
        Assert.Equal(People[0].Id, result.MatchedPersonId);
    }

    [Theory]
    [InlineData("وضعیت کل چک ها رو میخوام بدونم", true)]
    [InlineData("همه چک‌های سراسری", true)]
    [InlineData("وضعیت چک‌های شرکت پارس", false)]
    [InlineData("چک‌های همین شرکت", false)]
    public void IsGlobalChecksRequest_DetectsGlobalScopeWithoutOverridingCompanyScope(string text, bool expected)
    {
        Assert.Equal(expected, AccountingAssistantIntentAnalyzer.IsGlobalChecksRequest(text));
    }

    [Theory]
    [InlineData("وضعیت کل پرداخت‌ها", true)]
    [InlineData("گزارش همه دریافت‌ها در کل اطلاعات", true)]
    [InlineData("گزارش کل تخصیص‌ها", true)]
    [InlineData("گزارش پرداخت‌های شرکت پارس", false)]
    [InlineData("وضعیت دریافت‌های همین شرکت", false)]
    [InlineData("گزارش کل عملیات مالی شرکت پارس", false)]
    public void IsGlobalFinancialOperationsRequest_RespectsExplicitEntityScope(string text, bool expected)
    {
        Assert.Equal(expected, AccountingAssistantIntentAnalyzer.IsGlobalFinancialOperationsRequest(text));
    }

    [Theory]
    [InlineData("1234567890")]
    [InlineData("12345678901")]
    [InlineData("123-456-7890")]
    public void Analyze_Matches_exact_person_identifiers(string identifier)
    {
        var person = new AccountingAssistantPerson(
            Guid.NewGuid(), "شرکت شناسه‌دار", [PersonRoleType.Customer], [identifier]);

        var result = AccountingAssistantIntentAnalyzer.Analyze(
            $"مجموع مبلغ کل صورتحساب‌های فروش {identifier} تأییدشده", [person]);

        Assert.Equal(person.Id, result.MatchedPersonId);
    }

    [Theory]
    [InlineData("وضعیت چک‌های دریافتی شرکت پارس", true)]
    [InlineData("سررسید چک‌های شرکت پارس", true)]
    [InlineData("پرداخت با چک شرکت پارس", false)]
    [InlineData("گزارش دریافت از طریق چک شرکت پارس", false)]
    public void IsCheckRegisterQuestion_DistinguishesCheckRegisterFromCheckMethod(
        string text, bool expected)
    {
        Assert.Equal(expected, AccountingAssistantIntentAnalyzer.IsCheckRegisterQuestion(text));
    }

    [Theory]
    [InlineData("کد ملی ۱۲۳۴۵۶۷۸۹۰", true)]
    [InlineData("شناسه 123-456-7890", true)]
    [InlineData("صورتحساب‌های سال ۱۴۰۵", false)]
    [InlineData("شماره صورتحساب 123456789012345", false)]
    public void ContainsSensitiveIdentifier_DetectsTenAndElevenDigitCodesWithoutFlaggingDates(
        string text, bool expected)
    {
        Assert.Equal(expected, AccountingAssistantIntentAnalyzer.ContainsSensitiveIdentifier(text));
    }

    [Theory]
    [InlineData("کد ملی ۱۲۳۴۵۶۷۸۹۰", true)]
    [InlineData("شماره صورتحساب 123456789012345", true)]
    [InlineData("تاریخ ۱۴۰۵/۰۱/۰۱", false)]
    public void ContainsLongNumericToken_PreventsSendingLongNumbersToOnlineModel(string text, bool expected)
    {
        Assert.Equal(expected, AccountingAssistantIntentAnalyzer.ContainsLongNumericToken(text));
    }

    [Fact]
    public void Analyze_RecognizesStandaloneCompanyName()
    {
        var result = AccountingAssistantIntentAnalyzer.Analyze("شرکت پارس", People);
        Assert.Equal(AccountingAssistantIntentKind.PersonOrCompanyOverview, result.Kind);
        Assert.Equal(People[0].Id, result.MatchedPersonId);
    }

    [Fact]
    public void Analyze_RecognizesContiguousPartialCompanyName()
    {
        var result = AccountingAssistantIntentAnalyzer.Analyze("پایون پلیمر", People);
        Assert.Equal(AccountingAssistantIntentKind.PersonOrCompanyOverview, result.Kind);
        Assert.Equal("پایون پلیمر پرنیا", result.MatchedPersonName);
    }

    [Fact]
    public void Analyze_DoesNotGuessWhenCompanyNameContainsTypo()
    {
        var result = AccountingAssistantIntentAnalyzer.Analyze("پایون پلیمر پرینا", People);
        Assert.Null(result.MatchedPersonId);
        Assert.Null(result.MatchedPersonName);
    }

    [Fact]
    public void Analyze_ReturnsChoicesWhenPartialNameMatchesMultipleCompanies()
    {
        var result = AccountingAssistantIntentAnalyzer.Analyze("پایون", People);
        Assert.NotNull(result.CandidateNames);
        Assert.Contains("پایون پلیمر پرنیا", result.CandidateNames!);
        Assert.Contains("پایون تجارت پارس", result.CandidateNames!);
    }

    [Fact]
    public void Analyze_RecognizesFollowUpOnlyWhenConversationHasContext()
    {
        Assert.Equal(AccountingAssistantIntentKind.Unknown,
            AccountingAssistantIntentAnalyzer.Analyze("جمعش چقدر شد؟", People).Kind);
        Assert.Equal(AccountingAssistantIntentKind.FollowUp,
            AccountingAssistantIntentAnalyzer.Analyze("جمعش چقدر شد؟", People, hasPreviousTopic: true).Kind);
    }

    [Fact]
    public void Normalize_HandlesPersianArabicCharactersAndDigits()
    {
        Assert.Equal("شرکت پارس 1405",
            AccountingAssistantIntentAnalyzer.Normalize("شرکت پارس ۱۴۰۵"));
        Assert.Equal("تایید جدول پرداخت",
            AccountingAssistantIntentAnalyzer.Normalize("تأييد جدول پرداخت"));
    }
}
