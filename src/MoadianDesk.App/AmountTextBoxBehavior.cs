using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MoadianDesk.App;

public static class AmountTextBoxBehavior
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached("IsEnabled", typeof(bool), typeof(AmountTextBoxBehavior), new PropertyMetadata(false, OnChanged));
    private static readonly DependencyProperty UpdatingProperty =
        DependencyProperty.RegisterAttached("Updating", typeof(bool), typeof(AmountTextBoxBehavior));

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);
    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box) return;
        if ((bool)e.NewValue)
        {
            box.TextChanged += TextChanged;
            box.GotKeyboardFocus += GotFocus;
            box.LostKeyboardFocus += LostFocus;
            if (!string.IsNullOrEmpty(box.Text)) Format(box, box.Text, box.CaretIndex);
        }
        else
        {
            box.TextChanged -= TextChanged;
            box.GotKeyboardFocus -= GotFocus;
            box.LostKeyboardFocus -= LostFocus;
        }
    }

    private static void GotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox box && Digits(box.Text) == "0") box.Clear();
    }

    private static void LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not TextBox box) return;
        if (string.IsNullOrWhiteSpace(box.Text)) box.Text = "0";
        else Format(box, box.Text, box.CaretIndex);
    }

    private static void TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox box && !(bool)box.GetValue(UpdatingProperty))
            Format(box, box.Text, box.CaretIndex);
    }

    private static void Format(TextBox box, string raw, int caret)
    {
        var normalized = Normalize(raw);
        var digits = new string(normalized.Where(char.IsDigit).ToArray());
        var before = new string(normalized.Take(Math.Clamp(caret, 0, normalized.Length)).Where(char.IsDigit).ToArray()).Length;
        if (digits.Length == 0)
        {
            if (box.Text.Length == 0) return;
            box.SetValue(UpdatingProperty, true);
            box.Text = string.Empty;
            box.CaretIndex = 0;
            box.SetValue(UpdatingProperty, false);
            return;
        }
        if (!long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value)) return;
        var formatted = value.ToString("#,##0", CultureInfo.InvariantCulture);
        if (formatted == box.Text) return;
        box.SetValue(UpdatingProperty, true);
        box.Text = formatted;
        var index = 0;
        var count = 0;
        while (index < formatted.Length && count < before)
        {
            if (char.IsDigit(formatted[index])) count++;
            index++;
        }
        box.CaretIndex = index;
        box.SetValue(UpdatingProperty, false);
    }

    private static string Digits(string value) => new(Normalize(value).Where(char.IsDigit).ToArray());
    private static string Normalize(string value) => value
        .Replace("۰","0").Replace("۱","1").Replace("۲","2").Replace("۳","3").Replace("۴","4")
        .Replace("۵","5").Replace("۶","6").Replace("۷","7").Replace("۸","8").Replace("۹","9")
        .Replace("٠","0").Replace("١","1").Replace("٢","2").Replace("٣","3").Replace("٤","4")
        .Replace("٥","5").Replace("٦","6").Replace("٧","7").Replace("٨","8").Replace("٩","9");
}