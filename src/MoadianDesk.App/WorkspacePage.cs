using System.Windows.Controls;
namespace MoadianDesk.App;
public class WorkspacePage : UserControl
{
    public event EventHandler? CloseRequested;
    protected void RequestClose() => CloseRequested?.Invoke(this, EventArgs.Empty);
}