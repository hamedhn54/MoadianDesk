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

namespace MoadianDesk.App;

public static class DataGridInteractionBehavior
{
    private static readonly HashSet<DataGrid> InitializedGrids = [];
    public static void Register()
    {
        EventManager.RegisterClassHandler(typeof(DataGrid), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(DataGrid_Loaded), true);
    }

    private static void DataGrid_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not DataGrid grid || !InitializedGrids.Add(grid)) return;
        grid.AlternationCount = int.MaxValue;
        grid.HeadersVisibility = DataGridHeadersVisibility.Column;
        grid.RowHeaderWidth = 0;
        AddRowNumberColumn(grid);
        grid.PreviewMouseLeftButtonUp += Grid_PreviewMouseLeftButtonUp;
    }

    private static void AddRowNumberColumn(DataGrid grid)
    {
        if (grid.Columns.Count > 0 && Equals(grid.Columns[0].Header, "ردیف")) return;
        var textFactory = new FrameworkElementFactory(typeof(TextBlock));
        textFactory.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        textFactory.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        textFactory.SetValue(TextBlock.FontSizeProperty, 10d);
        textFactory.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        var rowBinding = new Binding("(ItemsControl.AlternationIndex)")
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
