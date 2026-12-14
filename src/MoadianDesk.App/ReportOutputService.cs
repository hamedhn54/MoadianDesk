using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using ClosedXML.Excel;
using Microsoft.Win32;

namespace MoadianDesk.App;

internal static class ReportOutputService
{
    private sealed record ColumnInfo(string Header, string PropertyPath);

    public static void ExportToExcel(Window? owner, DataGrid grid, string title, string metadata)
    {
        ArgumentNullException.ThrowIfNull(grid);
        var columns = GetColumns(grid);
        if (columns.Count == 0) throw new InvalidOperationException("ستون قابل خروجی در گزارش پیدا نشد.");
        var dialog = new SaveFileDialog
        {
            Title = "ذخیره گزارش Excel", Filter = "Excel Workbook (*.xlsx)|*.xlsx",
            DefaultExt = ".xlsx", AddExtension = true,
            FileName = $"MoadianDesk-Report-{DateTime.Now:yyyyMMdd-HHmm}.xlsx"
        };
        if (dialog.ShowDialog(owner) != true) return;
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("گزارش");
        sheet.RightToLeft = true;
        sheet.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        sheet.Cell(1, 1).Value = title;
        sheet.Range(1, 1, 1, columns.Count).Merge();
        sheet.Cell(1, 1).Style.Font.Bold = true;
        sheet.Cell(1, 1).Style.Font.FontSize = 16;
        sheet.Cell(1, 1).Style.Font.FontColor = XLColor.White;
        sheet.Cell(1, 1).Style.Fill.BackgroundColor = XLColor.FromHtml("#1C2B40");
        sheet.Row(1).Height = 28;
        sheet.Cell(2, 1).Value = metadata;
        sheet.Range(2, 1, 2, columns.Count).Merge();
        sheet.Cell(2, 1).Style.Font.FontColor = XLColor.Gray;
        const int headerRow = 4;
        for (var index = 0; index < columns.Count; index++)
        {
            var cell = sheet.Cell(headerRow, index + 1);
            cell.Value = columns[index].Header;
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#344967");
            cell.Style.Alignment.WrapText = true;
        }
        var visibleItems = GetVisibleItems(grid);
        var rowIndex = headerRow + 1;
        foreach (var item in visibleItems)
        {
            for (var index = 0; index < columns.Count; index++)
            {
                var cell = sheet.Cell(rowIndex, index + 1);
                var value = GetExportValue(item, columns[index].PropertyPath);
                if (value is long number)
                {
                    if (number is > 999_999_999_999_999 or < -999_999_999_999_999)
                        cell.Value = number.ToString(CultureInfo.InvariantCulture);
                    else
                    {
                        cell.Value = number;
                        cell.Style.NumberFormat.Format = "#,##0";
                    }
                }
                else if (value is int integer)
                {
                    cell.Value = integer;
                    cell.Style.NumberFormat.Format = "#,##0";
                }
                else cell.Value = Convert.ToString(value, CultureInfo.CurrentCulture) ?? string.Empty;
            }
            rowIndex++;
        }

        if (visibleItems.Count > 0)
        {
            var totalRow = rowIndex;
            if (GetAmountPropertyName(columns[0].PropertyPath) is null)
                sheet.Cell(totalRow, 1).Value = "جمع کل";
            for (var index = 0; index < columns.Count; index++)
            {
                var propertyName = GetAmountPropertyName(columns[index].PropertyPath);
                if (propertyName is null) continue;
                var total = SumAmount(visibleItems, propertyName);
                var cell = sheet.Cell(totalRow, index + 1);
                if (total is > 999_999_999_999_999 or < -999_999_999_999_999)
                    cell.Value = total.ToString(CultureInfo.InvariantCulture);
                else
                {
                    cell.Value = total;
                    cell.Style.NumberFormat.Format = "#,##0";
                }
            }
            var totalRange = sheet.Range(totalRow, 1, totalRow, columns.Count);
            totalRange.Style.Font.Bold = true;
            totalRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF6");
            rowIndex++;
        }

        var lastRow = Math.Max(headerRow, rowIndex - 1);
        var range = sheet.Range(headerRow, 1, lastRow, columns.Count);
        range.Style.Border.BottomBorder = XLBorderStyleValues.Hair;
        range.SetAutoFilter();
        sheet.SheetView.FreezeRows(headerRow);
        sheet.Columns(1, columns.Count).AdjustToContents();
        foreach (var column in sheet.Columns(1, columns.Count))
            if (column.Width > 48) column.Width = 48;
        workbook.SaveAs(dialog.FileName);
        MessageBox.Show(owner, "فایل Excel با موفقیت ذخیره شد.", "خروجی گزارش", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    public static FlowDocument CreatePrintDocument(DataGrid grid, string title, string metadata)
    {
        ArgumentNullException.ThrowIfNull(grid);
        var columns = GetColumns(grid);
        if (columns.Count == 0) throw new InvalidOperationException("ستون قابل چاپ در گزارش پیدا نشد.");
        var document = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"), FontSize = 9,
            FlowDirection = FlowDirection.RightToLeft, PagePadding = new Thickness(34),
            PageWidth = 793.7, PageHeight = 1122.5, ColumnWidth = 725, ColumnGap = 0
        };
        document.Blocks.Add(new Paragraph(new Run(title))
        {
            FontSize = 18, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Right,
            Margin = new Thickness(0, 0, 0, 6)
        });
        document.Blocks.Add(new Paragraph(new Run(metadata))
        {
            FontSize = 9, Foreground = Brushes.Gray, TextAlignment = TextAlignment.Right,
            Margin = new Thickness(0, 0, 0, 16)
        });
        var table = new Table { CellSpacing = 0 };
        for (var index = 0; index < columns.Count; index++)
            table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        var headerGroup = new TableRowGroup();
        var header = new TableRow();
        foreach (var column in columns) header.Cells.Add(CreateCell(column.Header, true));
        headerGroup.Rows.Add(header);
        table.RowGroups.Add(headerGroup);
        var bodyGroup = new TableRowGroup();
        var visibleItems = GetVisibleItems(grid);
        foreach (var item in visibleItems)
        {
            var row = new TableRow();
            foreach (var column in columns)
            {
                var value = GetExportValue(item, column.PropertyPath);
                var text = value switch
                {
                    long number => number.ToString("N0", CultureInfo.GetCultureInfo("fa-IR")),
                    int number => number.ToString("N0", CultureInfo.GetCultureInfo("fa-IR")),
                    _ => Convert.ToString(value, CultureInfo.CurrentCulture) ?? string.Empty
                };
                row.Cells.Add(CreateCell(text, false));
            }
            bodyGroup.Rows.Add(row);
        }
        if (visibleItems.Count > 0)
        {
            var totalRow = new TableRow();
            for (var index = 0; index < columns.Count; index++)
            {
                var propertyName = GetAmountPropertyName(columns[index].PropertyPath);
                var text = propertyName is not null
                    ? SumAmount(visibleItems, propertyName).ToString("N0", CultureInfo.GetCultureInfo("fa-IR"))
                    : index == 0 ? "جمع کل" : string.Empty;
                totalRow.Cells.Add(CreateCell(text, true));
            }
            bodyGroup.Rows.Add(totalRow);
        }
        table.RowGroups.Add(bodyGroup);
        document.Blocks.Add(table);
        return document;
    }

    private static TableCell CreateCell(string text, bool header)
    {
        var paragraph = new Paragraph(new Run(text)) { Margin = new Thickness(2), TextAlignment = TextAlignment.Right };
        return new TableCell(paragraph)
        {
            Padding = new Thickness(5, 4, 5, 4), BorderBrush = Brushes.LightGray,
            BorderThickness = new Thickness(0.5),
            Foreground = header ? Brushes.White : Brushes.Black,
            Background = header ? new SolidColorBrush(Color.FromRgb(52, 73, 103)) : Brushes.White
        };
    }

    private static List<ColumnInfo> GetColumns(DataGrid grid) =>
        grid.Columns
            .Where(column => column.Visibility == Visibility.Visible && column is DataGridTextColumn { Binding: System.Windows.Data.Binding })
            .Select(column =>
            {
                var binding = (System.Windows.Data.Binding)((DataGridTextColumn)column).Binding;
                return new ColumnInfo(Convert.ToString(column.Header, CultureInfo.CurrentCulture) ?? string.Empty,
                    binding.Path?.Path ?? string.Empty);
            })
            .Where(column => !string.IsNullOrWhiteSpace(column.PropertyPath))
            .ToList();

    private static List<object> GetVisibleItems(DataGrid grid) =>
        grid.Items.Cast<object>()
            .Where(item => item is not null && item != CollectionView.NewItemPlaceholder)
            .ToList();

    private static long SumAmount(IEnumerable<object> items, string propertyName) =>
        items.Sum(item => Convert.ToInt64(
            item.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public)?.GetValue(item) ?? 0L,
            CultureInfo.InvariantCulture));

    private static string? GetAmountPropertyName(string path) => path switch
    {
        "TotalAmountLabel" => "TotalAmountRial",
        "SystemBalanceLabel" => "SystemBalanceRial",
        "BalanceLabel" => "BalanceRial",
        "InternalBalanceLabel" => "InternalBalanceRial",
        "AmountLabel" => "AmountRial",
        "AllocatedLabel" => "AllocatedRial",
        "ConfirmedLabel" => "ConfirmedRial",
        "PendingLabel" => "PendingRial",
        "NoResponseLabel" => "NoResponseRial",
        "UnallocatedLabel" => "UnallocatedRial",
        _ => null
    };

    private static object? GetExportValue(object item, string path)
    {
        var propertyName = GetAmountPropertyName(path) ?? path;
        return item.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public)?.GetValue(item);
    }
}

internal sealed class ReportPrintPreviewWindow : Window
{
    private readonly FlowDocument _document;
    private readonly string _title;

    public ReportPrintPreviewWindow(FlowDocument document, string title)
    {
        _document = document ?? throw new ArgumentNullException(nameof(document));
        _title = title;
        Title = $"پیش‌نمایش چاپ | {title}";
        Width = 1120; Height = 820; MinWidth = 800; MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = FlowDirection.RightToLeft;
        Background = new SolidColorBrush(Color.FromRgb(239, 243, 248));
        var layout = new DockPanel();
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(12) };
        var printButton = new Button
        {
            Content = "چاپ گزارش / ذخیره PDF", Padding = new Thickness(18, 9, 18, 9),
            Background = new SolidColorBrush(Color.FromRgb(28, 43, 64)), Foreground = Brushes.White,
            BorderThickness = new Thickness(0), Margin = new Thickness(0, 0, 8, 0)
        };
        printButton.Click += Print_Click;
        var closeButton = new Button { Content = "بستن", Padding = new Thickness(16, 9, 16, 9) };
        closeButton.Click += (_, _) => Close();
        toolbar.Children.Add(printButton); toolbar.Children.Add(closeButton);
        DockPanel.SetDock(toolbar, Dock.Top); layout.Children.Add(toolbar);
        layout.Children.Add(new FlowDocumentReader
        {
            Document = _document, ViewingMode = FlowDocumentReaderViewingMode.Page,
            IsFindEnabled = true, IsPrintEnabled = false,
            Zoom = 100, Background = Brushes.White, Margin = new Thickness(12)
        });
        Content = layout;
    }

    private void Print_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() == true)
            dialog.PrintDocument(((IDocumentPaginatorSource)_document).DocumentPaginator, _title);
    }
}
