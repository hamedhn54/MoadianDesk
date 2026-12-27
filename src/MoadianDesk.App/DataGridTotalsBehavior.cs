using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace MoadianDesk.App;

/// <summary>
/// Adds a shared, filter-aware totals footer to every DataGrid. The footer is hosted
/// outside the grid's scrolling rows, so it remains visible while the user scrolls.
/// </summary>
public static class DataGridTotalsBehavior
{
    private sealed class State
    {
        public Grid Host { get; init; } = null!;
        public Border FooterBorder { get; init; } = null!;
        public ScrollViewer FooterScroll { get; init; } = null!;
        public Grid FooterGrid { get; init; } = null!;
        public ScrollViewer? DataScroll { get; set; }
        public bool Updating { get; set; }
    }

    private static readonly ConditionalWeakTable<DataGrid, State> States = new();
    private static bool _registered;

    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        EventManager.RegisterClassHandler(typeof(DataGrid), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(DataGrid_Loaded), true);
    }

    private static void DataGrid_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not DataGrid grid || States.TryGetValue(grid, out _)) return;
        var state = TryWrapGrid(grid);
        if (state is null) return;
        States.Add(grid, state);

        grid.Columns.CollectionChanged += (_, _) => ScheduleUpdate(grid, state);
        ((INotifyCollectionChanged)grid.Items).CollectionChanged += (_, _) => ScheduleUpdate(grid, state);
        grid.Sorting += (_, _) => ScheduleUpdate(grid, state);
        grid.ColumnReordered += (_, _) => ScheduleUpdate(grid, state);
        grid.SizeChanged += (_, _) => ScheduleUpdate(grid, state);
        state.DataScroll = FindVisualChild<ScrollViewer>(grid);
        if (state.DataScroll is not null)
            state.DataScroll.ScrollChanged += (_, args) =>
            {
                if (Math.Abs(args.HorizontalChange) > 0.1)
                    state.FooterScroll.ScrollToHorizontalOffset(args.HorizontalOffset);
            };
        ScheduleUpdate(grid, state);
    }

    private static State? TryWrapGrid(DataGrid grid)
    {
        var parent = grid.Parent;
        var margin = grid.Margin;
        var width = grid.Width;
        var height = grid.Height;
        var minWidth = grid.MinWidth;
        var minHeight = grid.MinHeight;
        var maxWidth = grid.MaxWidth;
        var maxHeight = grid.MaxHeight;
        var horizontal = grid.HorizontalAlignment;
        var vertical = grid.VerticalAlignment;
        Grid host = new()
        {
            Margin = margin,
            Width = width,
            Height = height,
            MinWidth = minWidth,
            MinHeight = minHeight,
            MaxWidth = maxWidth,
            MaxHeight = maxHeight,
            HorizontalAlignment = horizontal,
            VerticalAlignment = vertical
        };

        if (parent is Border border && ReferenceEquals(border.Child, grid))
        {
            border.Child = null;
            border.Child = host;
        }
        else if (parent is Panel panel)
        {
            var index = panel.Children.IndexOf(grid);
            if (index < 0) return null;
            Grid.SetRow(host, Grid.GetRow(grid));
            Grid.SetColumn(host, Grid.GetColumn(grid));
            Grid.SetRowSpan(host, Grid.GetRowSpan(grid));
            Grid.SetColumnSpan(host, Grid.GetColumnSpan(grid));
            DockPanel.SetDock(host, DockPanel.GetDock(grid));
            Canvas.SetLeft(host, Canvas.GetLeft(grid));
            Canvas.SetTop(host, Canvas.GetTop(grid));
            Canvas.SetRight(host, Canvas.GetRight(grid));
            Canvas.SetBottom(host, Canvas.GetBottom(grid));
            panel.Children.RemoveAt(index);
            panel.Children.Insert(index, host);
        }
        else if (parent is ContentControl content && ReferenceEquals(content.Content, grid))
        {
            content.Content = null;
            content.Content = host;
        }
        else
        {
            return null;
        }

        host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Margin = new Thickness(0);
        grid.Width = double.NaN;
        grid.Height = double.NaN;
        grid.MinWidth = 0;
        grid.MinHeight = 0;
        grid.MaxWidth = double.PositiveInfinity;
        grid.MaxHeight = double.PositiveInfinity;
        grid.HorizontalAlignment = HorizontalAlignment.Stretch;
        grid.VerticalAlignment = VerticalAlignment.Stretch;
        Grid.SetRow(grid, 0);
        host.Children.Add(grid);

        var footerGrid = new Grid { Height = 34, VerticalAlignment = VerticalAlignment.Center };
        var footerScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            CanContentScroll = false,
            Content = footerGrid
        };
        var footerBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(238, 242, 247)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(213, 221, 232)),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = footerScroll,
            Visibility = Visibility.Collapsed
        };
        Grid.SetRow(footerBorder, 1);
        host.Children.Add(footerBorder);
        return new State { Host = host, FooterBorder = footerBorder, FooterScroll = footerScroll, FooterGrid = footerGrid };
    }

    private static void ScheduleUpdate(DataGrid grid, State state)
    {
        if (state.Updating || grid.Dispatcher.HasShutdownStarted) return;
        state.Updating = true;
        grid.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            state.Updating = false;
            if (grid.IsLoaded) UpdateFooter(grid, state);
        }));
    }

    private static void UpdateFooter(DataGrid grid, State state)
    {
        var columns = grid.Columns.Where(x => x.Visibility == Visibility.Visible)
            .OrderBy(x => x.DisplayIndex).ToList();
        state.FooterGrid.Children.Clear();
        state.FooterGrid.ColumnDefinitions.Clear();
        double totalWidth = 0;
        foreach (var column in columns)
        {
            var width = Math.Max(42, column.ActualWidth);
            state.FooterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
            totalWidth += width;
        }
        state.FooterGrid.Width = (double)totalWidth;
        if (columns.Count == 0)
        {
            state.FooterBorder.Visibility = Visibility.Collapsed;
            return;
        }

        var rows = grid.Items.Cast<object>()
            .Where(x => !ReferenceEquals(x, CollectionView.NewItemPlaceholder)).ToList();
        var hasTotals = false;
        var labelPlaced = false;
        for (var index = 0; index < columns.Count; index++)
        {
            var column = columns[index];
            var header = Convert.ToString(column.Header, CultureInfo.CurrentCulture) ?? string.Empty;
            var text = string.Empty;
            if (IsAmountColumn(header))
            {
                var path = column is DataGridBoundColumn bound && bound.Binding is Binding binding
                    ? binding.Path?.Path : null;
                if (!string.IsNullOrWhiteSpace(path))
                {
                    decimal sum = 0;
                    var found = false;
                    foreach (var item in rows)
                    {
                        var value = ResolvePath(item, path);
                        if (TryDecimal(value, out var number))
                        {
                            sum += number;
                            found = true;
                        }
                    }
                    if (found)
                    {
                        text = sum.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
                        hasTotals = true;
                    }
                }
            }
            else if (!labelPlaced && !header.Equals("ردیف", StringComparison.Ordinal))
            {
                text = "جمع";
                labelPlaced = true;
            }

            var cell = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(220, 226, 235)),
                BorderThickness = new Thickness(0, 0, 1, 0),
                Padding = new Thickness(7, 4, 7, 4),
                Child = new TextBlock
                {
                    Text = text,
                    FontWeight = FontWeights.Bold,
                    FontSize = 10.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(30, 48, 73)),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = string.IsNullOrEmpty(text) ? HorizontalAlignment.Stretch : HorizontalAlignment.Right,
                    TextAlignment = string.IsNullOrEmpty(text) ? TextAlignment.Left : TextAlignment.Right
                }
            };
            Grid.SetColumn(cell, index);
            state.FooterGrid.Children.Add(cell);
        }

        state.FooterBorder.Visibility = hasTotals ? Visibility.Visible : Visibility.Collapsed;
        if (state.DataScroll is not null)
            state.FooterScroll.ScrollToHorizontalOffset(state.DataScroll.HorizontalOffset);
    }

    private static bool IsAmountColumn(string header)
    {
        return header.Contains("مبلغ", StringComparison.OrdinalIgnoreCase) ||
               header.Contains("مانده", StringComparison.OrdinalIgnoreCase) ||
               header.Contains("تخصیص", StringComparison.OrdinalIgnoreCase) ||
               header.Contains("ارزش افزوده", StringComparison.OrdinalIgnoreCase) ||
               header.Contains("ریال", StringComparison.OrdinalIgnoreCase) ||
               header.Contains("جمع کل", StringComparison.OrdinalIgnoreCase);
    }

    private static object? ResolvePath(object source, string path)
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

    private static bool TryDecimal(object? value, out decimal result)
    {
        result = 0;
        if (value is null) return false;
        if (value is decimal d) { result = d; return true; }
        if (value is byte or short or int or long or float or double)
        {
            try { result = Convert.ToDecimal(value, CultureInfo.InvariantCulture); return true; }
            catch { return false; }
        }
        var text = Convert.ToString(value, CultureInfo.CurrentCulture);
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim().Replace("۰","0").Replace("۱","1").Replace("۲","2").Replace("۳","3")
            .Replace("۴","4").Replace("۵","5").Replace("۶","6").Replace("۷","7").Replace("۸","8").Replace("۹","9")
            .Replace("٠","0").Replace("١","1").Replace("٢","2").Replace("٣","3").Replace("٤","4")
            .Replace("٥","5").Replace("٦","6").Replace("٧","7").Replace("٨","8").Replace("٩","9")
            .Replace("٬", "").Replace(",", "").Replace("ریال", "").Trim();
        return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out result);
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) return match;
            var nested = FindVisualChild<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }
}
