using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ClosedXML.Excel;
using Microsoft.Win32;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public partial class MainWindow
{
    private List<Invoice> _analyticsInvoices = [];
    private List<PersonBalanceAnalyticsRow> _personBalanceRows = [];
    private List<InvoiceStatusAnalyticsRow> _invoiceStatusRows = [];
    private List<InvoiceAgingAnalyticsRow> _agingRows = [];
    private bool _analyticsLoading;

    private sealed record DonutSlice(string Key, string Label, long Value, int Count, string Tooltip, Color Color);
    private sealed record AnalyticsSliceTag(string Report, string Key);

    private sealed class PersonBalanceAnalyticsRow
    {
        public Guid PersonId { get; init; }
        public string Person { get; init; } = "";
        public string Role { get; init; } = "";
        public long Balance { get; init; }
        public int InvoiceCount { get; init; }
        public DateOnly? OldestInvoice { get; init; }
        public List<Invoice> Invoices { get; init; } = [];
    }

    private sealed class InvoiceStatusAnalyticsRow
    {
        public string Status { get; init; } = "";
        public long Amount { get; init; }
        public int Count { get; init; }
        public List<Invoice> Invoices { get; init; } = [];
    }

    private sealed class InvoiceAgingAnalyticsRow
    {
        public string Bucket { get; init; } = "";
        public long Balance { get; init; }
        public int InvoiceCount { get; init; }
        public int PersonCount { get; init; }
        public List<Invoice> Invoices { get; init; } = [];
    }

    private (DateOnly Start, DateOnly End) GetAnalyticsPeriod()
    {
        var startText = DashboardStartDateFilter.Text.Trim();
        var endText = DashboardEndDateFilter.Text.Trim();
        if (string.IsNullOrWhiteSpace(startText) && string.IsNullOrWhiteSpace(endText))
        {
            var period = GetDashboardPeriod();
            return (period.Start, period.End);
        }

        if (!TryParseJalaliDate(startText, out var start) || !TryParseJalaliDate(endText, out var end))
            throw new InvalidOperationException("برای بازه دلخواه، تاریخ شروع و پایان را با قالب شمسی ۱۴۰۵/۰۱/۰۱ وارد کن.");
        if (end < start)
            throw new InvalidOperationException("تاریخ پایان نمی‌تواند قبل از تاریخ شروع باشد.");
        return (start, end);
    }

    private static bool TryParseJalaliDate(string text, out DateOnly date)
    {
        date = default;
        var normalized = text
            .Replace('۰', '0').Replace('۱', '1').Replace('۲', '2').Replace('۳', '3')
            .Replace('۴', '4').Replace('۵', '5').Replace('۶', '6').Replace('۷', '7')
            .Replace('۸', '8').Replace('۹', '9').Replace('-', '/');
        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != 3 ||
            !int.TryParse(parts[0], out var year) ||
            !int.TryParse(parts[1], out var month) ||
            !int.TryParse(parts[2], out var day))
            return false;
        try
        {
            var value = new PersianCalendar().ToDateTime(year, month, day, 0, 0, 0, 0);
            date = DateOnly.FromDateTime(value);
            return true;
        }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    private async void DashboardCustomRangeApply_Click(object sender, RoutedEventArgs e)
    {
        await LoadDashboardAnalyticsAsync();
    }

    private async void DashboardCustomRangeClear_Click(object sender, RoutedEventArgs e)
    {
        DashboardStartDateFilter.Clear();
        DashboardEndDateFilter.Clear();
        await LoadDashboardAnalyticsAsync();
    }

    private async void DashboardAnalyticsMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && !_analyticsLoading)
            await LoadDashboardAnalyticsAsync();
    }

    private async Task LoadDashboardAnalyticsAsync()
    {
        if (_analyticsLoading) return;
        _analyticsLoading = true;
        try
        {
            var period = GetAnalyticsPeriod();
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            _analyticsInvoices = await db.Invoices.AsNoTracking().Include(x => x.Person)
                .Where(x => x.IssueDate.HasValue && x.IssueDate.Value >= period.Start && x.IssueDate.Value <= period.End)
                .ToListAsync();
            _analyticsInvoices = _analyticsInvoices.Where(x => !x.IsRejected).ToList();

            BuildPersonBalanceReport();
            BuildInvoiceStatusReport();
            BuildAgingReport();
            DashboardUpdatedText.Text = $"به‌روزرسانی: {DateTime.Now:HH:mm} · گزارش‌ها: {FormatJalaliDate(period.Start)} تا {FormatJalaliDate(period.End)}";
        }
        catch (Exception ex)
        {
            DashboardPersonBalanceChart.Children.Clear();
            DashboardInvoiceStatusChart.Children.Clear();
            DashboardAgingChart.Children.Clear();
            DashboardPersonBalanceLegend.Children.Clear();
            DashboardInvoiceStatusLegend.Children.Clear();
            DashboardAgingLegend.Children.Clear();
            var message = ex.Message;
            DashboardPersonBalanceLegend.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick, FontSize = 10 });
            DashboardInvoiceStatusLegend.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick, FontSize = 10 });
            DashboardAgingLegend.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick, FontSize = 10 });
        }
        finally
        {
            _analyticsLoading = false;
        }
    }

    private void BuildPersonBalanceReport()
    {
        var direction = SelectedTag(DashboardPersonBalanceMode) == "Purchase"
            ? InvoiceDirection.Purchase : InvoiceDirection.Sales;
        var open = _analyticsInvoices.Where(x => x.Direction == direction &&
            x.SettlementMethod.Contains("نسیه", StringComparison.Ordinal) &&
            x.IsEligibleForDefinitiveBalance && !x.IsVoided && !x.IsAwaitingResponse &&
            x.InternalBalanceRial > 0).ToList();
        _personBalanceRows = open.GroupBy(x => new { x.PersonId, Name = x.Person?.DisplayName ?? "بدون نام" })
            .Select(g => new PersonBalanceAnalyticsRow
            {
                PersonId = g.Key.PersonId,
                Person = g.Key.Name,
                Role = direction == InvoiceDirection.Purchase ? "تأمین‌کننده" : "مشتری",
                Balance = g.Sum(x => x.InternalBalanceRial),
                InvoiceCount = g.Count(),
                OldestInvoice = g.Where(x => x.IssueDate.HasValue).Select(x => x.IssueDate).Min(),
                Invoices = g.OrderByDescending(x => x.InternalBalanceRial).ToList()
            })
            .OrderByDescending(x => x.Balance).ToList();

        var top = _personBalanceRows.Take(5).ToList();
        var slices = top.Select((x, i) => new DonutSlice(x.PersonId.ToString("N"), x.Person,
            x.Balance, x.InvoiceCount,
            $"{x.Person}\nمانده: {FormatRial(x.Balance)}\nسهم: {Percent(x.Balance, _personBalanceRows.Sum(r => r.Balance))}\nصورتحساب باز: {x.InvoiceCount:N0}",
            Palette[i % Palette.Length])).ToList();
        var other = _personBalanceRows.Skip(5).ToList();
        if (other.Count > 0)
            slices.Add(new DonutSlice("other", "سایر اشخاص", other.Sum(x => x.Balance), other.Sum(x => x.InvoiceCount),
                $"سایر اشخاص\nمانده: {FormatRial(other.Sum(x => x.Balance))}\nتعداد اشخاص: {other.Count:N0}\nصورتحساب باز: {other.Sum(x => x.InvoiceCount):N0}",
                Color.FromRgb(155, 163, 177)));

        var total = _personBalanceRows.Sum(x => x.Balance);
        DashboardPersonBalanceCenterValue.Text = FormatCompactRial(total);
        RenderAnalyticsDonut(DashboardPersonBalanceChart, DashboardPersonBalanceLegend, slices, "PersonBalance");
    }

    private void BuildInvoiceStatusReport()
    {
        var direction = SelectedTag(DashboardInvoiceStatusDirection) == "Purchase"
            ? InvoiceDirection.Purchase : InvoiceDirection.Sales;
        var invoices = _analyticsInvoices.Where(x => x.Direction == direction).ToList();
        _invoiceStatusRows = invoices.GroupBy(GetInvoiceStatusLabel)
            .Select(g => new InvoiceStatusAnalyticsRow
            {
                Status = g.Key,
                Amount = g.Sum(x => x.TotalAmountRial),
                Count = g.Count(),
                Invoices = g.OrderByDescending(x => x.IssueDate).ToList()
            })
            .OrderBy(x => StatusOrder(x.Status)).ToList();

        var metric = SelectedTag(DashboardInvoiceStatusMetric);
        var total = metric == "Amount" ? _invoiceStatusRows.Sum(x => x.Amount) : _invoiceStatusRows.Sum(x => (long)x.Count);
        DashboardInvoiceStatusCenterValue.Text = metric == "Amount"
            ? FormatCompactRial(total) : total.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        var slices = _invoiceStatusRows.Select((x, i) =>
        {
            var value = metric == "Amount" ? x.Amount : x.Count;
            return new DonutSlice(x.Status, x.Status, value, x.Count,
                $"{x.Status}\nتعداد: {x.Count:N0}\nمبلغ: {FormatRial(x.Amount)}\nسهم: {Percent(value, total)}",
                Palette[i % Palette.Length]);
        }).ToList();
        RenderAnalyticsDonut(DashboardInvoiceStatusChart, DashboardInvoiceStatusLegend, slices, "InvoiceStatus");
    }

    private void BuildAgingReport()
    {
        var direction = SelectedTag(DashboardAgingMode) == "Purchase"
            ? InvoiceDirection.Purchase : InvoiceDirection.Sales;
        var today = DateOnly.FromDateTime(DateTime.Today);
        var open = _analyticsInvoices.Where(x => x.Direction == direction &&
            x.SettlementMethod.Contains("نسیه", StringComparison.Ordinal) &&
            x.IsEligibleForDefinitiveBalance && !x.IsVoided && !x.IsAwaitingResponse &&
            x.InternalBalanceRial > 0 && x.IssueDate.HasValue).ToList();

        var buckets = new[] { "کمتر از ۳۰ روز", "۳۰ تا ۵۹ روز", "۶۰ تا ۸۹ روز", "۹۰ روز و بیشتر" };
        _agingRows = buckets.Select((bucket, index) =>
        {
            var selected = open.Where(x =>
            {
                var age = Math.Max(0, today.DayNumber - x.IssueDate!.Value.DayNumber);
                return index switch
                {
                    0 => age < 30,
                    1 => age is >= 30 and < 60,
                    2 => age is >= 60 and < 90,
                    _ => age >= 90
                };
            }).ToList();
            return new InvoiceAgingAnalyticsRow
            {
                Bucket = bucket,
                Balance = selected.Sum(x => x.InternalBalanceRial),
                InvoiceCount = selected.Count,
                PersonCount = selected.Select(x => x.PersonId).Distinct().Count(),
                Invoices = selected.OrderBy(x => x.IssueDate).ToList()
            };
        }).ToList();

        var total = _agingRows.Sum(x => x.Balance);
        DashboardAgingCenterValue.Text = FormatCompactRial(total);
        var slices = _agingRows.Select((x, i) => new DonutSlice(x.Bucket, x.Bucket, x.Balance, x.InvoiceCount,
            $"{x.Bucket}\nمانده: {FormatRial(x.Balance)}\nسهم: {Percent(x.Balance, total)}\nصورتحساب: {x.InvoiceCount:N0}\nاشخاص: {x.PersonCount:N0}",
            Palette[i % Palette.Length])).ToList();
        RenderAnalyticsDonut(DashboardAgingChart, DashboardAgingLegend, slices, "Aging");
    }

    private static readonly Color[] Palette =
    [
        Color.FromRgb(48, 145, 112), Color.FromRgb(72, 118, 190), Color.FromRgb(218, 157, 65),
        Color.FromRgb(190, 92, 92), Color.FromRgb(126, 104, 170), Color.FromRgb(119, 133, 148)
    ];

    private static string SelectedTag(ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";

    private static string Percent(long value, long total) =>
        total <= 0 ? "۰٪" : (100d * value / total).ToString("0.0", CultureInfo.GetCultureInfo("fa-IR")) + "٪";

    private static string FormatCompactRial(long value)
    {
        if (value == 0) return "۰ ریال";
        var billions = value / 1_000_000_000d;
        if (Math.Abs(billions) >= 1)
            return billions.ToString("0.##", CultureInfo.GetCultureInfo("fa-IR")) + " میلیارد";
        var millions = value / 1_000_000d;
        return millions.ToString("0.##", CultureInfo.GetCultureInfo("fa-IR")) + " میلیون";
    }

    private static string GetInvoiceStatusLabel(Invoice invoice)
    {
        var status = invoice.SystemStatus ?? "";
        var subject = invoice.SubjectType ?? "";
        if (invoice.IsVoided || status.Contains("باطل", StringComparison.OrdinalIgnoreCase)) return "باطل‌شده";
        if (subject.Contains("اصلاح", StringComparison.OrdinalIgnoreCase) || status.Contains("اصلاح", StringComparison.OrdinalIgnoreCase)) return "اصلاحی";
        if (invoice.IsAwaitingResponse || status.Contains("انتظار", StringComparison.OrdinalIgnoreCase)) return "در انتظار واکنش";
        if (status.Contains("تایید", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("تأیید", StringComparison.OrdinalIgnoreCase) ||
            invoice.IsEligibleForDefinitiveBalance) return "تأییدشده";
        return string.IsNullOrWhiteSpace(status) ? "سایر وضعیت‌ها" : status;
    }

    private static int StatusOrder(string status) => status switch
    {
        "تأییدشده" => 0,
        "در انتظار واکنش" => 1,
        "باطل‌شده" => 2,
        "اصلاحی" => 3,
        _ => 4
    };

    private void RenderAnalyticsDonut(Canvas canvas, StackPanel legend, List<DonutSlice> slices, string report)
    {
        canvas.Children.Clear();
        legend.Children.Clear();
        var total = slices.Sum(x => x.Value);
        if (total <= 0)
        {
            legend.Children.Add(new TextBlock { Text = "برای دوره انتخاب‌شده اطلاعاتی وجود ندارد.", Foreground = Brushes.Gray, FontSize = 10, TextWrapping = TextWrapping.Wrap });
            return;
        }

        const double center = 90, outer = 78, inner = 48;
        var angle = -90d;
        foreach (var slice in slices.Where(x => x.Value > 0))
        {
            var sweep = 360d * slice.Value / total;
            if (sweep < 0.1) continue;
            var start = PointOnCircle(center, center, outer, angle);
            var end = PointOnCircle(center, center, outer, angle + sweep);
            var innerEnd = PointOnCircle(center, center, inner, angle + sweep);
            var innerStart = PointOnCircle(center, center, inner, angle);
            var figure = new PathFigure { StartPoint = start, IsClosed = true, IsFilled = true };
            figure.Segments.Add(new ArcSegment(end, new Size(outer, outer), 0, sweep > 180, SweepDirection.Clockwise, true));
            figure.Segments.Add(new LineSegment(innerEnd, true));
            figure.Segments.Add(new ArcSegment(innerStart, new Size(inner, inner), 0, sweep > 180, SweepDirection.Counterclockwise, true));
            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            var path = new Path
            {
                Data = geometry,
                Fill = new SolidColorBrush(slice.Color),
                Stroke = Brushes.White,
                StrokeThickness = 1.5,
                ToolTip = slice.Tooltip,
                Tag = new AnalyticsSliceTag(report, slice.Key),
                Cursor = Cursors.Hand
            };
            ToolTipService.SetInitialShowDelay(path, 0);
            path.MouseLeftButtonUp += DashboardAnalyticsSlice_Click;
            canvas.Children.Add(path);
            angle += sweep;
        }

        foreach (var slice in slices)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2), Cursor = Cursors.Hand, Tag = new AnalyticsSliceTag(report, slice.Key), ToolTip = slice.Tooltip };
            ToolTipService.SetInitialShowDelay(row, 0);
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new Border { Width = 8, Height = 8, Background = new SolidColorBrush(slice.Color), CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Center });
            var label = new TextBlock { Text = slice.Label, FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(55, 69, 87)), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            var value = new TextBlock { Text = report == "InvoiceStatus" && SelectedTag(DashboardInvoiceStatusMetric) == "Count" ? slice.Value.ToString("N0", CultureInfo.GetCultureInfo("fa-IR")) : FormatCompactRial(slice.Value), FontSize = 9, Foreground = new SolidColorBrush(Color.FromRgb(105, 118, 135)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
            Grid.SetColumn(value, 2);
            row.Children.Add(value);
            row.MouseLeftButtonUp += DashboardAnalyticsSlice_Click;
            legend.Children.Add(row);
        }
    }

    private static Point PointOnCircle(double cx, double cy, double radius, double angle)
    {
        var radians = angle * Math.PI / 180d;
        return new Point(cx + radius * Math.Cos(radians), cy + radius * Math.Sin(radians));
    }

    private async void DashboardAnalyticsSlice_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: AnalyticsSliceTag tag }) return;
        await ShowAnalyticsSliceDetailsAsync(tag);
        e.Handled = true;
    }

    private Task ShowAnalyticsSliceDetailsAsync(AnalyticsSliceTag tag)
    {
        IEnumerable<DashboardDetailRow> rows = [];
        string title = "", subtitle = "";
        if (tag.Report == "PersonBalance")
        {
            var direction = SelectedTag(DashboardPersonBalanceMode) == "Purchase" ? InvoiceDirection.Purchase : InvoiceDirection.Sales;
            var people = tag.Key == "other"
                ? _personBalanceRows.Skip(5).ToList()
                : _personBalanceRows.Where(x => x.PersonId.ToString("N") == tag.Key).ToList();
            var invoices = people.SelectMany(x => x.Invoices).ToList();
            rows = ToDashboardRows(invoices, direction == InvoiceDirection.Purchase ? "خرید نسیه" : "فروش نسیه");
            title = tag.Key == "other" ? "جزئیات سایر اشخاص" : $"صورتحساب‌های باز {people.FirstOrDefault()?.Person}";
            subtitle = $"اشخاص: {people.Count:N0} · مانده: {FormatRial(people.Sum(x => x.Balance))}";
        }
        else if (tag.Report == "InvoiceStatus")
        {
            var status = _invoiceStatusRows.FirstOrDefault(x => x.Status == tag.Key);
            if (status is not null)
            {
                rows = ToDashboardRows(status.Invoices, status.Status);
                title = $"صورتحساب‌های {status.Status}";
                subtitle = $"تعداد: {status.Count:N0} · مبلغ: {FormatRial(status.Amount)}";
            }
        }
        else if (tag.Report == "Aging")
        {
            var bucket = _agingRows.FirstOrDefault(x => x.Bucket == tag.Key);
            if (bucket is not null)
            {
                rows = ToDashboardRows(bucket.Invoices, "مانده نسیه · " + bucket.Bucket);
                title = $"جزئیات مانده {bucket.Bucket}";
                subtitle = $"مانده: {FormatRial(bucket.Balance)} · مبنای سن: تاریخ صدور صورتحساب (سررسید مستقل در داده فعلی موجود نیست).";
            }
        }
        ShowDashboardDetails(title, subtitle + " · برای ورود به پرونده صورتحساب، روی ردیف دوبار کلیک کن.", rows);
        return Task.CompletedTask;
    }

    private IEnumerable<DashboardDetailRow> ToDashboardRows(IEnumerable<Invoice> invoices, string type) =>
        invoices.OrderByDescending(x => x.InternalBalanceRial).Select(x => new DashboardDetailRow
        {
            Date = x.IssueDate.HasValue ? FormatJalaliDate(x.IssueDate.Value) : "—",
            Person = x.Person?.DisplayName ?? "—",
            Reference = x.TaxInvoiceNumber,
            Type = type,
            Amount = FormatRial(x.TotalAmountRial),
            Balance = FormatRial(x.InternalBalanceRial),
            Status = GetInvoiceStatusLabel(x),
            SourceId = x.Id,
            SourceType = "Invoice",
            TaxInvoiceNumber = x.TaxInvoiceNumber
        });

    private async void DashboardAnalyticsExport_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string report }) return;
        try
        {
            var period = GetAnalyticsPeriod();
            var dialog = new SaveFileDialog
            {
                Filter = "فایل اکسل (*.xlsx)|*.xlsx",
                FileName = $"{report}-{DateTime.Now:yyyyMMdd-HHmm}.xlsx",
                Title = "ذخیره خروجی گزارش"
            };
            if (dialog.ShowDialog(this) != true) return;
            using var workbook = new XLWorkbook();
            var sheet = workbook.Worksheets.Add("گزارش");
            sheet.Cell(1, 1).Value = "گزارش";
            sheet.Cell(1, 2).Value = report switch
            {
                "PersonBalance" => "سهم اشخاص از مانده حساب‌ها",
                "InvoiceStatus" => "وضعیت صورتحساب‌ها",
                _ => "طبقه‌بندی سنی مانده صورتحساب‌های نسیه"
            };
            sheet.Cell(2, 1).Value = "بازه گزارش";
            sheet.Cell(2, 2).Value = $"{FormatJalaliDate(period.Start)} تا {FormatJalaliDate(period.End)}";
            var row = 4;
            if (report == "PersonBalance")
            {
                sheet.Cell(row, 1).Value = "شخص"; sheet.Cell(row, 2).Value = "نوع حساب"; sheet.Cell(row, 3).Value = "مانده (ریال)"; sheet.Cell(row, 4).Value = "تعداد صورتحساب باز"; sheet.Cell(row, 5).Value = "قدیمی‌ترین تاریخ";
                foreach (var x in _personBalanceRows) { row++; sheet.Cell(row, 1).Value = x.Person; sheet.Cell(row, 2).Value = x.Role; sheet.Cell(row, 3).Value = x.Balance; sheet.Cell(row, 4).Value = x.InvoiceCount; sheet.Cell(row, 5).Value = x.OldestInvoice.HasValue ? FormatJalaliDate(x.OldestInvoice.Value) : "—"; }
            }
            else if (report == "InvoiceStatus")
            {
                sheet.Cell(row, 1).Value = "وضعیت"; sheet.Cell(row, 2).Value = "تعداد"; sheet.Cell(row, 3).Value = "مبلغ کل (ریال)";
                foreach (var x in _invoiceStatusRows) { row++; sheet.Cell(row, 1).Value = x.Status; sheet.Cell(row, 2).Value = x.Count; sheet.Cell(row, 3).Value = x.Amount; }
            }
            else
            {
                sheet.Cell(row, 1).Value = "گروه سنی"; sheet.Cell(row, 2).Value = "مانده (ریال)"; sheet.Cell(row, 3).Value = "تعداد صورتحساب"; sheet.Cell(row, 4).Value = "تعداد اشخاص"; sheet.Cell(row, 5).Value = "مبنای محاسبه";
                foreach (var x in _agingRows) { row++; sheet.Cell(row, 1).Value = x.Bucket; sheet.Cell(row, 2).Value = x.Balance; sheet.Cell(row, 3).Value = x.InvoiceCount; sheet.Cell(row, 4).Value = x.PersonCount; sheet.Cell(row, 5).Value = "تاریخ صدور؛ تاریخ سررسید مستقل در مدل فعلی موجود نیست"; }
            }
            FormatExcelSheet(sheet, row);
            workbook.SaveAs(dialog.FileName);
            MessageBox.Show(this, "فایل اکسل با موفقیت ذخیره شد.", "خروجی گزارش", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"ساخت خروجی اکسل ناموفق بود: {ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void DashboardDetailsExport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (DashboardDetailsGrid.ItemsSource is not IEnumerable<DashboardDetailRow> rows) return;
            var data = rows.ToList();
            if (data.Count == 0)
            {
                MessageBox.Show(this, "جزئیاتی برای خروجی وجود ندارد.", "خروجی اکسل", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var dialog = new SaveFileDialog { Filter = "فایل اکسل (*.xlsx)|*.xlsx", FileName = $"Dashboard-Details-{DateTime.Now:yyyyMMdd-HHmm}.xlsx" };
            if (dialog.ShowDialog(this) != true) return;
            using var workbook = new XLWorkbook();
            var sheet = workbook.Worksheets.Add("جزئیات");
            var headers = new[] { "تاریخ", "شخص", "شماره / شرح", "نوع", "مبلغ (ریال)", "مانده (ریال)", "وضعیت" };
            for (var i = 0; i < headers.Length; i++) sheet.Cell(1, i + 1).Value = headers[i];
            for (var i = 0; i < data.Count; i++)
            {
                var r = i + 2; var x = data[i];
                sheet.Cell(r, 1).Value = x.Date; sheet.Cell(r, 2).Value = x.Person; sheet.Cell(r, 3).Value = x.Reference;
                sheet.Cell(r, 4).Value = x.Type; sheet.Cell(r, 5).Value = x.Amount; sheet.Cell(r, 6).Value = x.Balance; sheet.Cell(r, 7).Value = x.Status;
            }
            FormatExcelSheet(sheet, data.Count + 1);
            workbook.SaveAs(dialog.FileName);
            MessageBox.Show(this, "فایل اکسل جزئیات با موفقیت ذخیره شد.", "خروجی گزارش", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"ساخت خروجی اکسل ناموفق بود: {ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static void FormatExcelSheet(IXLWorksheet sheet, int lastRow)
    {
        var header = sheet.Row(4);
        header.Style.Font.Bold = true;
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF5");
        sheet.RightToLeft = true;
        sheet.SheetView.FreezeRows(4);
        sheet.Range(4, 1, Math.Max(4, lastRow), sheet.LastColumnUsed()?.ColumnNumber() ?? 1).SetAutoFilter();
        sheet.Columns().AdjustToContents();
        sheet.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
    }
}
