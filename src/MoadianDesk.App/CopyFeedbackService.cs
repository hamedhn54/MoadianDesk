using System;
using System.Windows;

namespace MoadianDesk.App;

public static class CopyFeedbackService
{
    public static event EventHandler<string>? NotificationRequested;

    public static bool Copy(string? value, string message)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        try
        {
            Clipboard.SetText(value);
            NotificationRequested?.Invoke(null, message);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
