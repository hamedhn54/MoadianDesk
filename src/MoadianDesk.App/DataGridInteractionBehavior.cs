using System;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Windows.Threading;

namespace MoadianDesk.App;

public static class DataGridInteractionBehavior
{
    private static readonly ConditionalWeakTable<DataGrid, object> InitializedGrids = new();
    public static void Register()
    {
        EventManager.RegisterClassHandler(typeof(DataGrid), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(DataGrid_Loaded), true);
    }

    private static void DataGrid_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not DataGrid grid || InitializedGrids.TryGetValue(grid, out _)) return;
        InitializedGrids.Add(grid, new object());
        grid.HeadersVisibility = DataGridHeadersVisibility.Column;
        grid.RowHeaderWidth = 0;
        AddRowNumberColumn(grid);
        grid.LoadingRow += Grid_LoadingRow;
        grid.ItemContainerGenerator.ItemsChanged += (_, _) => ScheduleVisibleRowNumberRefresh(grid);
        grid.Sorting += (_, _) => ScheduleVisibleRowNumberRefresh(grid);
        grid.PreviewMouseLeftButtonUp += Grid_PreviewMouseLeftButtonUp;
        ScheduleVisibleRowNumberRefresh(grid);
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
        var rowBinding = new Binding(nameof(DataGridRow.Header))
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
    private static void Grid_LoadingRow(object? sender, DataGridRowEventArgs e)
    {
        var index = e.Row.GetIndex();
        e.Row.Header = index >= 0 ? index + 1 : null;
    }

    private static void ScheduleVisibleRowNumberRefresh(DataGrid grid)
    {
        grid.Dispatcher.BeginInvoke(DispatcherPriority.Background,
            new Action(() => RefreshVisibleRowNumbers(grid)));
    }

    private static void RefreshVisibleRowNumbers(DataGrid grid)
    {
        if (!grid.IsLoaded || grid.Items.Count == 0) return;
        for (var index = 0; index < grid.Items.Count; index++)
        {
            if (grid.ItemContainerGenerator.ContainerFromIndex(index) is DataGridRow row)
                row.Header = index + 1;
        }
    }

    private static void Grid_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid) return;
        var cell = FindVisualParent<DataGridCell>(e.OriginalSource as DependencyObject);
        if (cell?.Column is not DataGridBoundColumn column ||
            column.Binding is not Binding binding ||
            string.IsNullOrWhiteSpace(binding.Path?.Path)) return;

        var path = binding.Path.Path;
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
        var index = value is int number ? number : -1;
        return index < 0 ? string.Empty : (index + 1).ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
