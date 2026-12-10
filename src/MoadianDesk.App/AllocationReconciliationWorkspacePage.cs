using System.Windows;
using System.Windows.Controls;

namespace MoadianDesk.App;

public sealed class AllocationReconciliationWorkspacePage : WorkspacePage
{
    public AllocationReconciliationWorkspacePage()
    {
        FlowDirection = FlowDirection.RightToLeft;
        var tabs = new TabControl { Margin = new Thickness(4, 8, 4, 8), Background = System.Windows.Media.Brushes.Transparent };
        tabs.Items.Add(new TabItem { Header = "مدیریت تخصیص‌ها", Content = new AllocationManagementPage() });
        tabs.Items.Add(new TabItem { Header = "یک عملیات به چند صورتحساب", Content = new AllocationWorkspacePage() });
        tabs.Items.Add(new TabItem { Header = "چند عملیات به یک صورتحساب", Content = new InvoiceAllocationWorkspacePage() });
        Content = tabs;
    }
}
