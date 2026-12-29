using System.Globalization;
using MoadianDesk.Core.Entities;
using MoadianDesk.Services.AccountingAssistant;
using Xunit;

namespace MoadianDesk.Tests.AccountingAssistant;

public sealed class AccountingAssistantQuestionParserTests
{
    [Fact]
    public void Normalize_unifies_arabic_persian_characters_digits_and_spacing()
    {
        Assert.Equal("شرکت 123 الف", AccountingAssistantQuestionParser.Normalize("شركت ۱۲۳‌الف"));
        Assert.Equal("تایید شده", AccountingAssistantQuestionParser.Normalize("تأييد شده"));
    }

    [Fact]
    public void Invoice_total_without_metric_requests_clarification()
    {
        var person = NewPerson("شرکت نمونه", PersonRoleType.Customer);
        var result = AccountingAssistantQuestionParser.Parse("مجموع فاکتورهای فروش شرکت نمونه را حساب کن", [person]);

        Assert.Equal(AccountingAssistantClarification.Metric, result.Clarification);
        Assert.Null(result.Metric);
        Assert.Equal(person.Id, result.Person?.Id);
    }

    [Fact]
    public void Invoice_total_without_status_requests_clarification()
    {
        var person = NewPerson("شرکت نمونه", PersonRoleType.Customer);
        var result = AccountingAssistantQuestionParser.Parse(
            "جمع مبلغ کل صورتحساب های فروش شرکت نمونه", [person]);

        Assert.Equal(AccountingAssistantClarification.Status, result.Clarification);
        Assert.Equal(AccountingAssistantMetric.TotalAmount, result.Metric);
        Assert.Null(result.StatusScope);
    }

    [Fact]
    public void Explicit_query_resolves_person_direction_metric_and_status()
    {
        var person = NewPerson("شرکت نمونه", PersonRoleType.Customer);
        var result = AccountingAssistantQuestionParser.Parse(
            "مجموع مبلغ کل صورتحساب های فروش شرکت نمونه تایید سیستمی را حساب کن", [person]);

        Assert.Equal(AccountingAssistantClarification.None, result.Clarification);
        Assert.Equal(person.Id, result.Person?.Id);
        Assert.Equal(InvoiceDirection.Sales, result.Direction);
        Assert.Equal(AccountingAssistantMetric.TotalAmount, result.Metric);
        Assert.Equal(AccountingAssistantStatusScope.Definitive, result.StatusScope);
    }

    [Fact]
    public void Person_with_both_roles_requires_direction_clarification()
    {
        var person = NewPerson("شرکت نمونه", PersonRoleType.Customer, PersonRoleType.Supplier);
        var result = AccountingAssistantQuestionParser.Parse(
            "مجموع مبلغ کل صورتحساب شرکت نمونه تایید شده", [person]);

        Assert.Equal(AccountingAssistantClarification.Direction, result.Clarification);
    }

    [Fact]
    public void Similar_person_names_are_not_guessed()
    {
        var people = new[]
        {
            NewPerson("شرکت نمونه الف", PersonRoleType.Customer),
            NewPerson("شرکت نمونه ب", PersonRoleType.Customer)
        };
        var result = AccountingAssistantQuestionParser.Parse(
            "مجموع مبلغ کل صورتحساب های فروش شرکت نمونه الف یا شرکت نمونه ب", people);

        Assert.Equal(AccountingAssistantClarification.Person, result.Clarification);
        Assert.Equal(2, result.PersonCandidates.Count);
    }

    [Fact]
    public void Explicit_person_choice_resolves_multiple_name_matches()
    {
        var first = NewPerson("شرکت نمونه الف", PersonRoleType.Customer);
        var second = NewPerson("شرکت نمونه ب", PersonRoleType.Customer);
        var people = new[] { first, second };
        var question = "مجموع مبلغ کل صورتحساب های فروش شرکت نمونه الف یا شرکت نمونه ب تایید شده";

        var ambiguous = AccountingAssistantQuestionParser.Parse(question, people);
        var selected = AccountingAssistantQuestionParser.Parse(question, people, second.Id);

        Assert.Equal(AccountingAssistantClarification.Person, ambiguous.Clarification);
        Assert.Equal(AccountingAssistantClarification.None, selected.Clarification);
        Assert.Equal(second.Id, selected.Person?.Id);
    }

    [Fact]
    public void Query_mentioning_both_purchase_and_sales_requires_clarification()
    {
        var person = NewPerson("شرکت نمونه", PersonRoleType.Customer, PersonRoleType.Supplier);
        var result = AccountingAssistantQuestionParser.Parse(
            "مجموع مبلغ کل صورتحساب های خرید و فروش شرکت نمونه تایید شده", [person]);

        Assert.Equal(AccountingAssistantClarification.Direction, result.Clarification);
    }

    [Fact]
    public void Explicit_Jalali_year_is_returned_as_a_date_filter()
    {
        var person = NewPerson("شرکت نمونه", PersonRoleType.Customer);
        var result = AccountingAssistantQuestionParser.Parse(
            "مجموع مبلغ کل صورتحساب های فروش شرکت نمونه تایید شده در سال 1405", [person]);

        Assert.Null(result.Error);
        Assert.NotNull(result.DateRange);
        var calendar = new PersianCalendar();
        Assert.Equal(1405, calendar.GetYear(result.DateRange!.FromDate.ToDateTime(TimeOnly.MinValue)));
        Assert.Equal(1405, calendar.GetYear(result.DateRange.ToDate.ToDateTime(TimeOnly.MinValue)));
    }
    [Fact]
    public void Definitive_status_excludes_awaiting_rejected_and_voided_invoices()
    {
        var definitive = new Invoice { IsEligibleForDefinitiveBalance = true };
        var awaiting = new Invoice { IsAwaitingResponse = true };
        var rejected = new Invoice { IsRejected = true };
        var voided = new Invoice { IsVoided = true };

        Assert.True(AccountingAssistantQuestionParser.MatchesStatus(definitive, AccountingAssistantStatusScope.Definitive));
        Assert.False(AccountingAssistantQuestionParser.MatchesStatus(awaiting, AccountingAssistantStatusScope.Definitive));
        Assert.False(AccountingAssistantQuestionParser.MatchesStatus(rejected, AccountingAssistantStatusScope.Definitive));
        Assert.False(AccountingAssistantQuestionParser.MatchesStatus(voided, AccountingAssistantStatusScope.Definitive));
        Assert.True(AccountingAssistantQuestionParser.MatchesStatus(voided, AccountingAssistantStatusScope.All));
    }

    private static AccountingAssistantPerson NewPerson(string name, params PersonRoleType[] roles) =>
        new(Guid.NewGuid(), name, roles);
}
