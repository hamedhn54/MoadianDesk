using Xunit;
using MoadianDesk.Services.AccountingAssistant;

namespace MoadianDesk.Tests.AccountingAssistant;

public sealed class AssistantReadOnlyToolPolicyTests
{
    private readonly AssistantReadOnlyToolPolicy _policy = new();

    [Theory]
    [InlineData("read_invoice")]
    [InlineData("search_people")]
    [InlineData("list_checks")]
    [InlineData("get_transaction")]
    [InlineData("report_allocations")]
    [InlineData("compare_periods")]
    public void Allows_read_only_tool_names(string name) =>
        Assert.True(_policy.IsAllowed(name));

    [Theory]
    [InlineData("create_payment")]
    [InlineData("update_invoice")]
    [InlineData("delete_person")]
    [InlineData("write_allocation")]
    [InlineData("save_check")]
    [InlineData("void_transaction")]
    [InlineData("allocate_invoice")]
    [InlineData("execute_sql")]
    [InlineData("read_sql")]
    [InlineData("read_command")]
    [InlineData("run_command")]
    public void Rejects_mutating_or_unbounded_tool_names(string name) =>
        Assert.False(_policy.IsAllowed(name));

    [Theory]
    [InlineData("")]
    [InlineData("read_")]
    [InlineData("unknown_operation")]
    public void Rejects_unknown_tool_names(string name) =>
        Assert.False(_policy.IsAllowed(name));

    [Fact]
    public void Default_accounting_tools_are_explicitly_read_only_and_allowed()
    {
        var tools = AssistantAccountingReadTools.CreateDefault();

        Assert.Equal(7, tools.Count);
        Assert.All(tools, tool => Assert.True(_policy.IsAllowed(tool.Descriptor.Name)));
        Assert.Contains(tools, tool => tool.Descriptor.Area == AssistantReadOnlyArea.LegalKnowledge);
        Assert.Contains(tools, tool => tool.Descriptor.Area == AssistantReadOnlyArea.Dashboard);
    }
}
