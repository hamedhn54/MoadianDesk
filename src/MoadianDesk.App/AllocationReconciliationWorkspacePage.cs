using System.Windows;
using System.Windows.Controls;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public sealed class AllocationReconciliationWorkspacePage : WorkspacePage
{
    public AllocationReconciliationWorkspacePage()
    {
        FlowDirection = FlowDirection.RightToLeft;
        var tabs = new TabControl { Margin = new Thickness(4, 8, 4, 8), Background = System.Windows.Media.Brushes.Transparent };
        var session = AccessControlContext.Current;
        var canView = session is null || session.HasPermission(CompanyPermission.ViewAllocations) ||
                      session.HasPermission(CompanyPermission.ManageAllocations);
        var canManage = session is null || session.HasPermission(CompanyPermission.ManageAllocations);

        if (canView)
            tabs.Items.Add(new TabItem { Header = "مدیریت تخصیص‌ها", Content = new AllocationManagementPage() });
        if (canManage)
        {
            tabs.Items.Add(new TabItem { Header = "یک عملیات به چند صورتحساب", Content = new AllocationWorkspacePage() });
            tabs.Items.Add(new TabItem { Header = "چند عملیات به یک صورتحساب", Content = new InvoiceAllocationWorkspacePage() });
        }
        if (tabs.Items.Count == 0)
            tabs.Items.Add(new TabItem { Header = "بدون دسترسی", Content = new TextBlock { Text = "برای مشاهده یا مدیریت تخصیص‌ها مجوزی صادر نشده است.", Margin = new Thickness(24), VerticalAlignment = VerticalAlignment.Center } });
        Content = tabs;
    }
}
