using System.Text.Json;
using MoadianDesk.Data;

namespace MoadianDesk.Services.AccountingAssistant;

public enum AssistantReadOnlyArea
{
    People,
    Invoices,
    FinancialOperations,
    Allocations,
    Checks,
    Reports,
    LegalKnowledge,
    Dashboard
}

public sealed class AssistantReadOnlyAccessPolicy
{
    public void Demand(AssistantReadOnlyArea area)
    {
        var permission = area switch
        {
            AssistantReadOnlyArea.People => CompanyPermission.ViewPeople,
            AssistantReadOnlyArea.Invoices => CompanyPermission.ViewInvoices,
            AssistantReadOnlyArea.FinancialOperations => CompanyPermission.ViewFinancialOperations,
            AssistantReadOnlyArea.Allocations => CompanyPermission.ViewAllocations,
            AssistantReadOnlyArea.Checks => CompanyPermission.ViewFinancialOperations,
            AssistantReadOnlyArea.Reports => CompanyPermission.ViewReports,
            AssistantReadOnlyArea.LegalKnowledge => CompanyPermission.ViewReports,
            AssistantReadOnlyArea.Dashboard => CompanyPermission.ViewDashboard,
            _ => throw new UnauthorizedAccessException("حوزه اطلاعاتی شناخته‌شده نیست.")
        };
        AccessControlContext.Demand(permission);
    }
}

public sealed record AssistantReadOnlyToolDescriptor(
    string Name,
    string Description,
    AssistantReadOnlyArea Area);

public interface IAssistantReadOnlyTool
{
    AssistantReadOnlyToolDescriptor Descriptor { get; }
    Task<string> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken);
}

/// <summary>
/// The only execution boundary for model-requested tools. A tool must be explicitly
/// registered, use a read-only name, and pass the user's area permission before it runs.
/// </summary>
public sealed class AssistantReadOnlyToolRegistry
{
    private readonly IReadOnlyDictionary<string, IAssistantReadOnlyTool> _tools;
    private readonly AssistantReadOnlyToolPolicy _namePolicy;
    private readonly AssistantReadOnlyAccessPolicy _accessPolicy;

    public AssistantReadOnlyToolRegistry(
        IEnumerable<IAssistantReadOnlyTool> tools,
        AssistantReadOnlyToolPolicy? namePolicy = null,
        AssistantReadOnlyAccessPolicy? accessPolicy = null)
    {
        _namePolicy = namePolicy ?? new AssistantReadOnlyToolPolicy();
        _accessPolicy = accessPolicy ?? new AssistantReadOnlyAccessPolicy();
        var materialized = tools?.ToList() ?? throw new ArgumentNullException(nameof(tools));
        foreach (var tool in materialized)
        {
            if (!_namePolicy.IsAllowed(tool.Descriptor.Name))
                throw new InvalidOperationException($"نام ابزار فقط‌خواندنی مجاز نیست: {tool.Descriptor.Name}");
        }
        _tools = materialized.ToDictionary(x => x.Descriptor.Name, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<AssistantReadOnlyToolDescriptor> Descriptors =>
        _tools.Values.Select(x => x.Descriptor).ToArray();

    public async Task<string> ExecuteAsync(
        string toolName,
        JsonElement arguments,
        CancellationToken cancellationToken = default)
    {
        if (!_namePolicy.IsAllowed(toolName) || !_tools.TryGetValue(toolName, out var tool))
            throw new UnauthorizedAccessException("این ابزار در فهرست ابزارهای فقط‌خواندنی مجاز نیست.");

        _accessPolicy.Demand(tool.Descriptor.Area);
        return await tool.ExecuteAsync(arguments, cancellationToken);
    }
}
