using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MoadianDesk.App;

public partial class MainWindow
{
    private void DashboardChartZoom_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string report }) return;

        DashboardZoomContent.Children.Clear();
        DashboardZoomTitle.Text = report switch
        {
            "Monthly" => "روند ماهانه خرید و فروش",
            "PersonBalance" => "سهم اشخاص از مانده حساب‌ها",
            "InvoiceStatus" => "وضعیت صورتحساب‌ها",
            "Aging" => "طبقه‌بندی سنی مانده نسیه",
            _ => "نمای بزرگ نمودار"
        };

        if (report == "Monthly")
        {
            DashboardZoomContent.Children.Add(CreateChartPreview(
                DashboardPurchaseSalesChart, 1080, 510));
        }
        else
        {
            var (chart, legend, centerValue, centerCaption) = report switch
            {
                "PersonBalance" => (DashboardPersonBalanceChart, DashboardPersonBalanceLegend,
                    DashboardPersonBalanceCenterValue.Text, "مانده کل"),
                "InvoiceStatus" => (DashboardInvoiceStatusChart, DashboardInvoiceStatusLegend,
                    DashboardInvoiceStatusCenterValue.Text, "کل صورتحساب‌ها"),
                _ => (DashboardAgingChart, DashboardAgingLegend,
                    DashboardAgingCenterValue.Text, "مانده باز")
            };

            var preview = new Grid { Margin = new Thickness(8, 8, 8, 18) };
            preview.RowDefinitions.Add(new RowDefinition { Height = new GridLength(430) });
            preview.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var chartArea = new Grid { Width = 430, Height = 410, HorizontalAlignment = HorizontalAlignment.Center };
            chartArea.Children.Add(CreateChartPreview(chart, 430, 410));
            var center = new StackPanel
            {
                Width = 190,
                Height = 92,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            center.Children.Add(new TextBlock
            {
                Text = centerValue,
                FontSize = 23,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(35, 48, 65)),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });
            center.Children.Add(new TextBlock
            {
                Text = centerCaption,
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromRgb(105, 118, 135)),
                TextAlignment = TextAlignment.Center
            });
            chartArea.Children.Add(center);
            preview.Children.Add(chartArea);

            var legendPreview = CreateChartPreview(legend, 1040, 190);
            Grid.SetRow(legendPreview, 1);
            preview.Children.Add(legendPreview);
            DashboardZoomContent.Children.Add(preview);
        }

        DashboardZoomOverlay.Visibility = Visibility.Visible;
        Panel.SetZIndex(DashboardZoomOverlay, 1000);
    }

    private static FrameworkElement CreateChartPreview(FrameworkElement source, double width, double height)
    {
        return new Border
        {
            Width = width,
            Height = height,
            Margin = new Thickness(8),
            Background = new VisualBrush(source)
            {
                Stretch = Stretch.Fill,
                AlignmentX = AlignmentX.Center,
                AlignmentY = AlignmentY.Center
            },
            SnapsToDevicePixels = true
        };
    }

    private void DashboardChartZoomClose_Click(object sender, RoutedEventArgs e)
    {
        DashboardZoomOverlay.Visibility = Visibility.Collapsed;
        DashboardZoomContent.Children.Clear();
    }

    private void DashboardChartZoomBackdrop_Click(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, DashboardZoomOverlay))
            DashboardChartZoomClose_Click(sender, e);
    }

    private void DashboardChartZoomPanel_MouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
    }
}
