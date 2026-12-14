using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MoadianDesk.App;

internal static class DataGridScrollBehavior
{
    private static bool _registered;

    public static void Register()
    {
        if (_registered) return;
        EventManager.RegisterClassHandler(
            typeof(DataGrid),
            UIElement.PreviewMouseWheelEvent,
            new MouseWheelEventHandler(OnPreviewMouseWheel),
            handledEventsToo: true);
        _registered = true;
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not DataGrid grid || e.Delta == 0) return;

        var inner = FindDescendantScrollViewer(grid);
        var outer = FindAncestorScrollViewer(grid);
        var direction = e.Delta > 0 ? -1 : 1;

        if (inner is not null && inner.ScrollableHeight > 0.5)
        {
            var canScrollInner = direction < 0
                ? inner.VerticalOffset > 0.5
                : inner.VerticalOffset < inner.ScrollableHeight - 0.5;

            if (canScrollInner)
            {
                var next = Math.Clamp(inner.VerticalOffset - (e.Delta * 0.45), 0, inner.ScrollableHeight);
                inner.ScrollToVerticalOffset(next);
                e.Handled = true;
                return;
            }
        }

        if (outer is not null && outer.ScrollableHeight > 0.5)
        {
            var next = Math.Clamp(outer.VerticalOffset - (e.Delta * 0.45), 0, outer.ScrollableHeight);
            outer.ScrollToVerticalOffset(next);
            e.Handled = true;
        }
    }

    private static ScrollViewer? FindDescendantScrollViewer(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer viewer) return viewer;
            var nested = FindDescendantScrollViewer(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private static ScrollViewer? FindAncestorScrollViewer(DependencyObject child)
    {
        var parent = VisualTreeHelper.GetParent(child);
        while (parent is not null)
        {
            if (parent is ScrollViewer viewer) return viewer;
            parent = VisualTreeHelper.GetParent(parent);
        }
        return null;
    }
}
