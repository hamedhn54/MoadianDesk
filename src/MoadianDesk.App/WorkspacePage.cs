using System.Windows;
using System.Windows.Controls;

namespace MoadianDesk.App;

public class WorkspacePage : UserControl
{
    private bool _wrappingContent;

    public event EventHandler? CloseRequested;

    /// <summary>Raised after a committed financial change so other open workspaces can refresh their read models.</summary>
    public static event EventHandler? FinancialDataChanged;

    public static void PublishFinancialDataChanged() =>
        FinancialDataChanged?.Invoke(null, EventArgs.Empty);

    protected void RequestClose() => CloseRequested?.Invoke(this, EventArgs.Empty);

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);

        // Every workspace page gets one pixel-based outer scroll surface.
        // Inner controls such as DataGrid keep their own scrolling behavior.
        if (_wrappingContent || newContent is null || newContent is ScrollViewer)
            return;

        _wrappingContent = true;
        try
        {
            Content = new ScrollViewer
            {
                Content = newContent,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                CanContentScroll = false,
                IsDeferredScrollingEnabled = false,
                PanningMode = PanningMode.VerticalOnly
            };
        }
        finally
        {
            _wrappingContent = false;
        }
    }
}
