using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace MoadianDesk.App;

internal sealed class AmountEditDialog : Window
{
    private readonly TextBox _amount;
    private readonly TextBox _notes;

    private AmountEditDialog(Window owner, long currentAmount, string title)
    {
        Owner = owner;
        Title = title;
        Width = 430;
        Height = 250;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        FlowDirection = FlowDirection.RightToLeft;
        Background = System.Windows.Media.Brushes.White;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");

        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = "مبلغ جدید (ریال)", Margin = new Thickness(0, 0, 0, 6), FontWeight = FontWeights.SemiBold });
        _amount = new TextBox { Text = currentAmount.ToString("N0"), Height = 36, Padding = new Thickness(8), VerticalContentAlignment = VerticalAlignment.Center };
        panel.Children.Add(_amount);
        panel.Children.Add(new TextBlock { Text = "یادداشت اصلاح (اختیاری)", Margin = new Thickness(0, 14, 0, 6) });
        _notes = new TextBox { Height = 36, Padding = new Thickness(8), VerticalContentAlignment = VerticalAlignment.Center };
        panel.Children.Add(_notes);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 18, 0, 0) };
        var save = new Button { Content = "ذخیره", Width = 90, Height = 34, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        save.Click += (_, _) => { if (TryParse(_amount.Text, out var value) && value > 0) { AmountRial = value; Notes = _notes.Text; DialogResult = true; } else MessageBox.Show(this, "مبلغ باید عدد صحیح و بیشتر از صفر باشد.", "مبلغ نامعتبر", MessageBoxButton.OK, MessageBoxImage.Warning); };
        var cancel = new Button { Content = "انصراف", Width = 90, Height = 34, IsCancel = true };
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;
    }

    public long AmountRial { get; private set; }
    public string? Notes { get; private set; }

    public static (long AmountRial, string? Notes)? ShowForAmount(Window owner, long currentAmount, string title)
    {
        var dialog = new AmountEditDialog(owner, currentAmount, title);
        return dialog.ShowDialog() == true ? (dialog.AmountRial, dialog.Notes) : null;
    }

    private static bool TryParse(string? value, out long amount)
    {
        amount = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var normalized = value.Trim()
            .Replace("۰", "0").Replace("۱", "1").Replace("۲", "2").Replace("۳", "3")
            .Replace("۴", "4").Replace("۵", "5").Replace("۶", "6").Replace("۷", "7")
            .Replace("۸", "8").Replace("۹", "9")
            .Replace("٠", "0").Replace("١", "1").Replace("٢", "2").Replace("٣", "3")
            .Replace("٤", "4").Replace("٥", "5").Replace("٦", "6").Replace("٧", "7")
            .Replace("٨", "8").Replace("٩", "9")
            .Replace(",", "").Replace("٬", "").Trim();
        return long.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out amount);
    }
}
