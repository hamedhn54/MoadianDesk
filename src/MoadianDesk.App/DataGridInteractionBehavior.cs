using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using System.Windows.Threading;

namespace MoadianDesk.App;

public static class DataGridInteractionBehavior
{
    private static readonly ConditionalWeakTable<DataGrid, object> InitializedGrids = new();
    private static readonly ConditionalWeakTable<DataGrid, HashSet<string>> RestoredColumnKeys = new();
    private static readonly object WidthStoreLock = new();
    private static readonly string WidthStorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MoadianDesk", "column-widths.json");
    public static void Register()
    {
        EventManager.RegisterClassHandler(typeof(DataGrid), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(DataGrid_Loaded), true);
        DataGridTotalsBehavior.Register();
    }

    private static void DataGrid_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not DataGrid grid || InitializedGrids.TryGetValue(grid, out _)) return;
        InitializedGrids.Add(grid, new object());
        grid.HeadersVisibility = DataGridHeadersVisibility.Column;
        grid.RowHeaderWidth = 0;
        grid.AlternationCount = int.MaxValue;
        // Some workspace grids create or replace their columns after Loaded.
        // Re-check after layout and whenever the column collection changes.
        grid.Columns.CollectionChanged += (_, _) =>
        {
            ScheduleRowNumberColumn(grid);
            grid.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => RestoreColumnWidths(grid)));
        };
        grid.Unloaded += (_, _) => SaveColumnWidths(grid);
        grid.ColumnReordered += (_, _) => SaveColumnWidths(grid);
        ScheduleRowNumberColumn(grid);
        grid.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => RestoreColumnWidths(grid)));
        grid.PreviewMouseLeftButtonUp += (sender, args) =>
        {
            Grid_PreviewMouseLeftButtonUp(sender, args);
            SaveColumnWidths(grid);
        };
    }

    private static void ScheduleRowNumberColumn(DataGrid grid)
    {
        if (!grid.Dispatcher.HasShutdownStarted)
            grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => AddRowNumberColumn(grid)));
    }

    private static void AddRowNumberColumn(DataGrid grid)
    {
        for (var index = 0; index < grid.Columns.Count; index++)
            if (Equals(grid.Columns[index].Header, "ردیف")) return;
        var textFactory = new FrameworkElementFactory(typeof(TextBlock));
        textFactory.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        textFactory.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        textFactory.SetValue(TextBlock.FontSizeProperty, 10d);
        textFactory.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        var rowBinding = new Binding(".")
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(DataGridRow), 1),
            Converter = new RowNumberConverter()
        };
        textFactory.SetBinding(TextBlock.TextProperty, rowBinding);
        grid.Columns.Insert(0, new DataGridTemplateColumn
        {
            Header = "ردیف",
            Width = new DataGridLength(58),
            IsReadOnly = true,
            CanUserSort = false,
            CanUserReorder = false,
            CellTemplate = new DataTemplate { VisualTree = textFactory }
        });
    }
    private static string GetGridWidthKey(DataGrid grid)
    {
        var owner = FindVisualParent<WorkspacePage>(grid);
        var pageKey = owner?.GetType().FullName ?? "Global";
        var columnKeys = string.Join("|", grid.Columns
            .Where(column => !Equals(column.Header, "ردیف"))
            .Select(GetColumnWidthKey)
            .OrderBy(key => key, StringComparer.Ordinal));
        var stableGridName = !string.IsNullOrWhiteSpace(grid.Name)
            ? grid.Name
            : System.Windows.Automation.AutomationProperties.GetName(grid);
        return $"{pageKey}::{stableGridName}::{columnKeys}";
    }

    private static string GetColumnWidthKey(DataGridColumn column)
    {
        if (column.Header is string header && !string.IsNullOrWhiteSpace(header))
            return header.Trim();
        if (column is DataGridBoundColumn bound && bound.Binding is Binding binding &&
            !string.IsNullOrWhiteSpace(binding.Path?.Path))
            return binding.Path.Path;
        return column.GetType().Name;
    }

    private static Dictionary<string, Dictionary<string, double>> ReadColumnWidthStore()
    {
        lock (WidthStoreLock)
        {
            try
            {
                if (!File.Exists(WidthStorePath))
                    return new Dictionary<string, Dictionary<string, double>>();
                return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, double>>>(
                    File.ReadAllText(WidthStorePath)) ?? new Dictionary<string, Dictionary<string, double>>();
            }
            catch
            {
                return new Dictionary<string, Dictionary<string, double>>();
            }
        }
    }

    private static void RestoreColumnWidths(DataGrid grid)
    {
        if (grid.Columns.Count == 0) return;
        var store = ReadColumnWidthStore();
        if (!store.TryGetValue(GetGridWidthKey(grid), out var widths)) return;
        var restored = RestoredColumnKeys.GetValue(grid, _ => new HashSet<string>(StringComparer.Ordinal));
        foreach (var column in grid.Columns)
        {
            if (Equals(column.Header, "ردیف")) continue;
            var key = GetColumnWidthKey(column);
            if (restored.Contains(key)) continue;
            if (widths.TryGetValue(key, out var width) &&
                double.IsFinite(width) && width is >= 48 and <= 2000)
            {
                column.Width = new DataGridLength(width);
                restored.Add(key);
            }
        }
    }

    private static void SaveColumnWidths(DataGrid grid)
    {
        if (grid.Columns.Count == 0) return;
        lock (WidthStoreLock)
        {
            try
            {
                var store = File.Exists(WidthStorePath)
                    ? JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, double>>>(File.ReadAllText(WidthStorePath))
                        ?? new Dictionary<string, Dictionary<string, double>>()
                    : new Dictionary<string, Dictionary<string, double>>();
                var widths = new Dictionary<string, double>();
                foreach (var column in grid.Columns)
                {
                    if (Equals(column.Header, "ردیف")) continue;
                    var width = column.ActualWidth;
                    if (double.IsFinite(width) && width is >= 48 and <= 2000)
                        widths[GetColumnWidthKey(column)] = width;
                }
                if (widths.Count == 0) return;
                store[GetGridWidthKey(grid)] = widths;
                var directory = Path.GetDirectoryName(WidthStorePath);
                if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
                File.WriteAllText(WidthStorePath, JsonSerializer.Serialize(store));
            }
            catch
            {
                // Column sizing is a convenience; a settings-file failure must not affect data entry.
            }
        }
    }

    private static void Grid_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid) return;
        var cell = FindVisualParent<DataGridCell>(e.OriginalSource as DependencyObject);
        if (cell is null) return;

        // Support both ordinary bound columns and template columns containing a
        // TextBlock whose Text is data-bound (common in invoice workspaces).
        var clickedText = FindVisualParent<TextBlock>(e.OriginalSource as DependencyObject);
        var clickedTextPath = clickedText is null
            ? null
            : BindingOperations.GetBinding(clickedText, TextBlock.TextProperty)?.Path?.Path;
        var path = cell.Column is DataGridBoundColumn boundColumn &&
                   boundColumn.Binding is Binding boundBinding
            ? boundBinding.Path?.Path
            : clickedTextPath ?? FindTextBindingPath(cell);
        if (string.IsNullOrWhiteSpace(path)) return;

        var leaf = path[(path.LastIndexOf('.') + 1)..];
        var isTaxNumber = leaf.Equals("TaxInvoiceNumber", StringComparison.OrdinalIgnoreCase) ||
                          leaf.Equals("InvoiceNumber", StringComparison.OrdinalIgnoreCase);
        var isPersonName = leaf.Equals("PersonName", StringComparison.OrdinalIgnoreCase) ||
                           leaf.Equals("DisplayName", StringComparison.OrdinalIgnoreCase) ||
                           leaf.Equals("CompanyName", StringComparison.OrdinalIgnoreCase) ||
                           leaf.Equals("Person", StringComparison.OrdinalIgnoreCase);

        if (!isTaxNumber && !isPersonName) return;
        var value = ResolvePath(cell.DataContext, path);
        if (value is null) return;
        if (isPersonName && value is not string)
            value = value.GetType().GetProperty("DisplayName", BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)?.GetValue(value) ?? value;
        CopyFeedbackService.Copy(Convert.ToString(value, CultureInfo.CurrentCulture),
            isTaxNumber ? "شماره مالیاتی کپی شد" : "نام شرکت کپی شد");
        e.Handled = true;
    }

    private static string? FindTextBindingPath(DependencyObject root)
    {
        if (root is TextBlock textBlock)
            return BindingOperations.GetBinding(textBlock, TextBlock.TextProperty)?.Path?.Path;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
        {
            var result = FindTextBindingPath(VisualTreeHelper.GetChild(root, index));
            if (!string.IsNullOrWhiteSpace(result)) return result;
        }
        return null;
    }

    private static object? ResolvePath(object? source, string path)
    {
        object? current = source;
        foreach (var segment in path.Split('.'))
        {
            if (current is null) return null;
            var property = current.GetType().GetProperty(segment,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase);
            if (property is null) return null;
            current = property.GetValue(current);
        }
        return current;
    }

    private static T? FindVisualParent<T>(DependencyObject? child) where T : DependencyObject
    {
        while (child is not null)
        {
            if (child is T parent) return parent;
            child = child is Visual or Visual3D
                ? VisualTreeHelper.GetParent(child)
                : LogicalTreeHelper.GetParent(child);
        }
        return null;
    }
}

public sealed class RowNumberConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var index = value is DataGridRow row ? row.GetIndex() : -1;
        return index < 0 ? string.Empty : (index + 1).ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
