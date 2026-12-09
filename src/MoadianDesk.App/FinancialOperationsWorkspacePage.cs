using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MoadianDesk.Core.Entities;

namespace MoadianDesk.App;

public sealed class FinancialOperationsWorkspacePage : WorkspacePage
{
    public FinancialOperationsWorkspacePage()
    {
        FlowDirection = FlowDirection.RightToLeft;
        Background = (Brush)Application.Current.FindResource("Brush.Canvas");

        var tabs = new TabControl
        {
            Margin = new Thickness(18, 12, 18, 18),
            Background = (Brush)Application.Current.FindResource("Brush.Canvas"),
            BorderThickness = new Thickness(0)
        };

        tabs.Items.Add(CreateTab("پرداخت‌ها و چک‌های صادرشده",
            new FinancialTransactionsWindow(FinancialTransactionDirection.Payment)));
        tabs.Items.Add(CreateTab("دریافت‌ها و چک‌های دریافتی",
            new FinancialTransactionsWindow(FinancialTransactionDirection.Receipt)));
        tabs.Items.Add(CreateTab("تخصیص به صورتحساب‌ها", new AllocationWorkspacePage()));
        tabs.Items.Add(CreateTab("مدیریت و پیگیری تخصیص‌ها", new AllocationManagementPage()));

        Content = tabs;
    }

    private static TabItem CreateTab(string title, WorkspacePage page) =>
        new() { Header = title, Content = page, Padding = new Thickness(12, 8, 12, 8) };
}