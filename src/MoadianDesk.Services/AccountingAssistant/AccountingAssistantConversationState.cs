using MoadianDesk.Core.Entities;

namespace MoadianDesk.Services.AccountingAssistant;

public enum AccountingAssistantConversationScope
{
    Unspecified,
    CurrentCompany,
    Global,
    Person
}

public sealed record AccountingAssistantConversationFilters(
    DateOnly? FromDate = null,
    DateOnly? ToDate = null,
    InvoiceDirection? InvoiceDirection = null,
    AccountingAssistantMetric? Metric = null,
    AccountingAssistantStatusScope? InvoiceStatus = null,
    string? PaymentStatus = null,
    string? FinancialMethod = null,
    string? CheckDateBasis = null,
    string? FinancialDirectionScope = null);

public enum AccountingAssistantResultKind
{
    None,
    Invoice,
    Check,
    Allocation,
    Transaction
}

public enum AccountingAssistantConversationTopic
{
    None,
    Invoice,
    Payment,
    Receipt,
    Allocation,
    Check,
    Legal,
    PersonOverview,
    General
}

/// <summary>
/// Holds short-lived, in-memory conversational state for one open assistant page.
/// It deliberately contains identifiers and user intent only, never accounting rows.
/// </summary>
public sealed class AccountingAssistantConversationState
{
    public Guid? ActivePersonId { get; private set; }
    public string? PendingQuestion { get; private set; }
    public Guid? PendingPersonId { get; private set; }
    public string? LastUserQuestion { get; private set; }
    public AccountingAssistantConversationTopic Topic { get; private set; }
    public AccountingAssistantConversationScope Scope { get; private set; }
    public AccountingAssistantConversationFilters Filters { get; private set; } = new();
    public DateTimeOffset? LastActivityAt { get; private set; }
    public AccountingAssistantResultKind LastResultKind { get; private set; }
    public IReadOnlyList<Guid> LastResultIds { get; private set; } = Array.Empty<Guid>();
    public DateTimeOffset? LastResultCapturedAt { get; private set; }
    public int LastResultPage { get; private set; }

    public void SetLastResult(AccountingAssistantResultKind kind, IEnumerable<Guid> ids)
    {
        LastResultKind = kind;
        LastResultIds = ids?.Distinct().ToArray() ?? Array.Empty<Guid>();
        LastResultCapturedAt = DateTimeOffset.UtcNow;
        LastResultPage = 0;
        LastActivityAt = DateTimeOffset.UtcNow;
    }

    public void ClearLastResult()
    {
        LastResultKind = AccountingAssistantResultKind.None;
        LastResultIds = Array.Empty<Guid>();
        LastResultCapturedAt = null;
        LastResultPage = 0;
    }

    public void ResetLastResultPage() => LastResultPage = 0;

    public bool GoToPreviousLastResultPage()
    {
        if (LastResultPage <= 0) return false;
        LastResultPage--;
        LastActivityAt = DateTimeOffset.UtcNow;
        return true;
    }

    public bool AdvanceLastResultPage()
    {
        if ((LastResultPage + 1) * 25 >= LastResultIds.Count) return false;
        LastResultPage++;
        LastActivityAt = DateTimeOffset.UtcNow;
        return true;
    }

    public bool HasPendingQuestion => !string.IsNullOrWhiteSpace(PendingQuestion);
    public bool HasActiveContext => ActivePersonId.HasValue || Topic != AccountingAssistantConversationTopic.None;

    public void BeginTurn(string question)
    {
        LastUserQuestion = question?.Trim();
        LastActivityAt = DateTimeOffset.UtcNow;
    }

    public void SetActivePerson(Guid? personId)
    {
        if (ActivePersonId != personId) ClearLastResult();
        ActivePersonId = personId;
        if (personId.HasValue)
        {
            Scope = AccountingAssistantConversationScope.Person;
        }
        else if (Scope == AccountingAssistantConversationScope.Person)
        {
            Scope = AccountingAssistantConversationScope.Unspecified;
        }
    }

    public void SetTopic(AccountingAssistantConversationTopic topic)
    {
        if (Topic != topic) ClearLastResult();
        Topic = topic;
        LastActivityAt = DateTimeOffset.UtcNow;
    }

    public void SetFilters(AccountingAssistantConversationFilters filters)
    {
        Filters = filters ?? new AccountingAssistantConversationFilters();
        LastActivityAt = DateTimeOffset.UtcNow;
    }

    public void ClearFilters()
    {
        Filters = new AccountingAssistantConversationFilters();
    }

    public void SetScope(AccountingAssistantConversationScope scope)
    {
        Scope = scope;
        if (scope == AccountingAssistantConversationScope.Global)
            ActivePersonId = null;
    }

    public void SetPending(string question, Guid? personId = null)
    {
        PendingQuestion = question?.Trim();
        PendingPersonId = personId;
    }

    public (string Question, Guid? PersonId)? TakePending(string answer)
    {
        if (!HasPendingQuestion) return null;
        var combined = $"{PendingQuestion} {answer}".Trim();
        var personId = PendingPersonId;
        ClearPending();
        return (combined, personId);
    }

    public void ClearPending()
    {
        PendingQuestion = null;
        PendingPersonId = null;
    }

    public void ClearEntityContext()
    {
        ActivePersonId = null;
        if (Scope == AccountingAssistantConversationScope.Person ||
            Scope == AccountingAssistantConversationScope.CurrentCompany)
            Scope = AccountingAssistantConversationScope.Unspecified;
    }

    public void ClearAll()
    {
        ActivePersonId = null;
        PendingQuestion = null;
        PendingPersonId = null;
        LastUserQuestion = null;
        LastActivityAt = null;
        ClearLastResult();
        Filters = new AccountingAssistantConversationFilters();
        Topic = AccountingAssistantConversationTopic.None;
        Scope = AccountingAssistantConversationScope.Unspecified;
    }

    public Guid? ResolvePerson(Guid? explicitlySelectedPersonId, bool explicitlyGlobal)
    {
        if (explicitlyGlobal) return null;
        return explicitlySelectedPersonId ?? ActivePersonId;
    }

    public static bool TryExtractAfterResetCommand(string question, out string remainingQuestion)
    {
        remainingQuestion = question ?? string.Empty;
        if (string.IsNullOrWhiteSpace(question)) return false;

        var normalized = question.Replace('ي', 'ی').Replace('ك', 'ک');
        var markers = new[] { "فراموش کن", "بی خیال", "بی‌خیال", "از اول", "شرکت قبلی رو در نظر نگیر", "شرکت قبلی را در نظر نگیر" };
        var markerIndex = -1;
        var markerLength = 0;
        foreach (var marker in markers)
        {
            var index = normalized.IndexOf(marker, StringComparison.Ordinal);
            if (index >= 0 && (markerIndex < 0 || index < markerIndex))
            {
                markerIndex = index;
                markerLength = marker.Length;
            }
        }

        if (markerIndex < 0) return false;
        remainingQuestion = normalized[(markerIndex + markerLength)..]
            .Trim(' ', ',', '،', '.', '؛', ';', ':', '!', '?');
        return true;
    }
}
