using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MoadianDesk.App;

/// <summary>Formats Jalali date input as yyyy/MM/dd while accepting digits only.</summary>
public static class DateTextBoxBehavior
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached("IsEnabled", typeof(bool), typeof(DateTextBoxBehavior),
            new PropertyMetadata(false, OnIsEnabledChanged));

    public static void SetIsEnabled(DependencyObject element, bool value) =>
        element.SetValue(IsEnabledProperty, value);

    public static bool GetIsEnabled(DependencyObject element) =>
        (bool)element.GetValue(IsEnabledProperty);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox textBox) return;
        if ((bool)e.NewValue)
        {
            textBox.PreviewTextInput += OnPreviewTextInput;
            textBox.PreviewKeyDown += OnPreviewKeyDown;
            DataObject.AddPastingHandler(textBox, OnPaste);
        }
        else
        {
            textBox.PreviewTextInput -= OnPreviewTextInput;
            textBox.PreviewKeyDown -= OnPreviewKeyDown;
            DataObject.RemovePastingHandler(textBox, OnPaste);
        }
    }

    private static void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is not TextBox box) return;
        e.Handled = true;
        var digits = NormalizeDigits(e.Text);
        if (digits.Length == 0) return;
        InsertDigits(box, digits);
    }

    private static void OnPaste(object sender, DataObjectPastingEventArgs e)
    {
        if (sender is not TextBox box) return;
        if (!e.SourceDataObject.GetDataPresent(DataFormats.Text, true))
        {
            e.CancelCommand();
            return;
        }
        var pasted = e.SourceDataObject.GetData(DataFormats.Text) as string ?? string.Empty;
        var digits = NormalizeDigits(pasted);
        e.CancelCommand();
        if (digits.Length > 0) InsertDigits(box, digits);
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key is not (Key.Back or Key.Delete)) return;

        var current = NormalizeDigits(box.Text);
        var start = CountDigits(box.Text, box.SelectionStart);
        var selected = CountDigits(box.Text.Substring(box.SelectionStart,
            Math.Max(0, box.SelectionLength)), Math.Max(0, box.SelectionLength));
        if (box.SelectionLength == 0)
        {
            if (e.Key == Key.Back && start > 0) start--;
            else if (e.Key == Key.Delete && start < current.Length) selected = 1;
        }
        if (selected > 0 || box.SelectionLength > 0)
        {
            current = current.Remove(start, Math.Min(selected, current.Length - start));
            SetFormatted(box, current, start);
            e.Handled = true;
        }
    }

    private static void InsertDigits(TextBox box, string inserted)
    {
        var current = NormalizeDigits(box.Text);
        var start = CountDigits(box.Text, box.SelectionStart);
        var selected = CountDigits(box.Text.Substring(box.SelectionStart,
            Math.Max(0, box.SelectionLength)), Math.Max(0, box.SelectionLength));
        current = current.Remove(start, Math.Min(selected, current.Length - start));
        var accepted = inserted[..Math.Min(inserted.Length, Math.Max(0, 8 - current.Length))];
        current = current.Insert(start, accepted);
        SetFormatted(box, current, start + accepted.Length);
    }

    private static void SetFormatted(TextBox box, string digits, int caretDigits)
    {
        var builder = new StringBuilder(10);
        for (var i = 0; i < digits.Length; i++)
        {
            if (i is 4 or 6) builder.Append('/');
            builder.Append(digits[i]);
        }
        box.Text = builder.ToString();
        var caret = caretDigits;
        if (caretDigits > 4) caret++;
        if (caretDigits > 6) caret++;
        box.CaretIndex = Math.Min(caret, box.Text.Length);
    }

    private static int CountDigits(string text, int characterIndex) =>
        NormalizeDigits(text[..Math.Clamp(characterIndex, 0, text.Length)]).Length;

    private static string NormalizeDigits(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (ch is >= '0' and <= '9') builder.Append(ch);
            else if (ch is >= '۰' and <= '۹') builder.Append((char)('0' + ch - '۰'));
            else if (ch is >= '٠' and <= '٩') builder.Append((char)('0' + ch - '٠'));
        }
        return builder.ToString();
    }
}