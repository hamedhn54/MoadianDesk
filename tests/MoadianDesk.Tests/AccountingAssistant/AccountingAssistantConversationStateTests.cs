using MoadianDesk.Services.AccountingAssistant;
using Xunit;

namespace MoadianDesk.Tests.AccountingAssistant;

public sealed class AccountingAssistantConversationStateTests
{
    [Fact]
    public void PendingAnswer_CombinesQuestionAndConsumesPendingState()
    {
        var state = new AccountingAssistantConversationState();
        var personId = Guid.NewGuid();
        state.SetPending("گزارش چک‌های", personId);

        var result = state.TakePending("شرکت پارس");

        Assert.Equal("گزارش چک‌های شرکت پارس", result?.Question);
        Assert.Equal(personId, result?.PersonId);
        Assert.False(state.HasPendingQuestion);
    }

    [Fact]
    public void GlobalScope_ClearsAndOverridesActivePerson()
    {
        var state = new AccountingAssistantConversationState();
        state.SetActivePerson(Guid.NewGuid());

        state.SetScope(AccountingAssistantConversationScope.Global);

        Assert.Null(state.ResolvePerson(null, explicitlyGlobal: true));
        Assert.Null(state.ActivePersonId);
    }

    [Fact]
    public void ExplicitPersonSelection_TakesPriorityOverPreviousContext()
    {
        var state = new AccountingAssistantConversationState();
        state.SetActivePerson(Guid.NewGuid());
        var newPerson = Guid.NewGuid();

        Assert.Equal(newPerson, state.ResolvePerson(newPerson, explicitlyGlobal: false));
    }

    [Theory]
    [InlineData("شرکت شمیم مدار رو فراموش کن. وضعیت کل چک‌ها رو می‌خوام", "وضعیت کل چک‌ها رو می‌خوام")]
    [InlineData("بی‌خیال شرکت قبلی؛ گزارش فروش", "شرکت قبلی؛ گزارش فروش")]
    [InlineData("شرکت قبلی رو در نظر نگیر، مانده کل", "مانده کل")]
    public void ResetCommand_ExtractsOnlyFollowingRequest(string question, string expected)
    {
        Assert.True(AccountingAssistantConversationState.TryExtractAfterResetCommand(question, out var remaining));
        Assert.Equal(expected, remaining);
    }

    [Fact]
    public void ClearAll_RemovesEveryConversationStateField()
    {
        var state = new AccountingAssistantConversationState();
        state.SetActivePerson(Guid.NewGuid());
        state.SetTopic(AccountingAssistantConversationTopic.Check);
        state.SetScope(AccountingAssistantConversationScope.Person);
        state.SetPending("سؤال نیمه‌تمام");
        state.BeginTurn("آخرین سؤال");

        state.ClearAll();

        Assert.Null(state.ActivePersonId);
        Assert.Null(state.PendingQuestion);
        Assert.Null(state.PendingPersonId);
        Assert.Null(state.LastUserQuestion);
        Assert.Equal(AccountingAssistantConversationTopic.None, state.Topic);
        Assert.Equal(AccountingAssistantConversationScope.Unspecified, state.Scope);
        Assert.Equal(new AccountingAssistantConversationFilters(), state.Filters);
        Assert.Null(state.LastActivityAt);
    }
    [Fact]
    public void LastResult_PreservesStableIdsAndKindForFollowUps()
    {
        var state = new AccountingAssistantConversationState();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        state.SetLastResult(AccountingAssistantResultKind.Check, [first, second, first]);

        Assert.Equal(AccountingAssistantResultKind.Check, state.LastResultKind);
        Assert.Equal(new[] { first, second }, state.LastResultIds);
        Assert.NotNull(state.LastResultCapturedAt);
    }

    [Fact]
    public void ClearAll_AlsoClearsLastReportResult()
    {
        var state = new AccountingAssistantConversationState();
        state.SetLastResult(AccountingAssistantResultKind.Transaction, [Guid.NewGuid()]);

        state.ClearAll();

        Assert.Equal(AccountingAssistantResultKind.None, state.LastResultKind);
        Assert.Empty(state.LastResultIds);
        Assert.Null(state.LastResultCapturedAt);
    }

    [Fact]
    public void ResultPaging_AdvancesOnlyWhenAnotherPageExists()
    {
        var state = new AccountingAssistantConversationState();
        state.SetLastResult(AccountingAssistantResultKind.Check, Enumerable.Range(0, 51).Select(_ => Guid.NewGuid()));

        Assert.True(state.AdvanceLastResultPage());
        Assert.Equal(1, state.LastResultPage);
        Assert.True(state.AdvanceLastResultPage());
        Assert.Equal(2, state.LastResultPage);
        Assert.False(state.AdvanceLastResultPage());
        Assert.Equal(2, state.LastResultPage);
    }

}

