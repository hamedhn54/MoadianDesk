using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MoadianDesk.Core.Formatting;

namespace MoadianDesk.App;

public sealed class JalaliCalendarPage : WorkspacePage
{
    private static readonly string[] MonthNames =
    [
        "فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور",
        "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند"
    ];
    private static readonly string[] WeekDays =
    [
        "شنبه", "یکشنبه", "دوشنبه", "سه‌شنبه", "چهارشنبه", "پنجشنبه", "جمعه"
    ];

    private readonly PersianCalendar _calendar = new();
    private readonly Grid _days = new() { Margin = new Thickness(0, 10, 0, 10) };
    private readonly TextBlock _monthTitle = new() { FontSize = 21, FontWeight = FontWeights.Bold, Foreground = Brush("#17243A") };
    private readonly TextBlock _selectedLabel = new() { FontSize = 12, Foreground = Brush("#526176") };
    private DateOnly _selectedDate;
    private int _year;
    private int _month;

    public JalaliCalendarPage()
    {
        FlowDirection = FlowDirection.RightToLeft;
        Background = Brush("#F4F6FA");
        var today = DateTime.Today;
        _selectedDate = DateOnly.FromDateTime(today);
        _year = _calendar.GetYear(today);
        _month = _calendar.GetMonth(today);

        var root = new Grid { Margin = new Thickness(30, 24, 30, 24) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var heading = new Grid { Margin = new Thickness(0, 0, 0, 18) };
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleStack = new StackPanel();
        titleStack.Children.Add(new TextBlock { Text = "تقویم شمسی", FontSize = 25, FontWeight = FontWeights.Bold, Foreground = Brush("#17243A") });
        titleStack.Children.Add(new TextBlock { Text = "نمایش ماهانه و انتخاب روز؛ مستقل از ثبت عملیات مالی", FontSize = 12, Foreground = Brush("#718096"), Margin = new Thickness(0, 5, 0, 0) });
        heading.Children.Add(titleStack);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        controls.Children.Add(ActionButton("ماه قبل", (_, _) => MoveMonth(-1)));
        controls.Children.Add(ActionButton("امروز", (_, _) => GoToday()));
        controls.Children.Add(ActionButton("ماه بعد", (_, _) => MoveMonth(1)));
        Grid.SetColumn(controls, 1);
        heading.Children.Add(controls);
        root.Children.Add(heading);

        _monthTitle.HorizontalAlignment = HorizontalAlignment.Center;
        _monthTitle.Margin = new Thickness(0, 0, 0, 8);
        Grid.SetRow(_monthTitle, 1);
        root.Children.Add(_monthTitle);

        var calendarCard = new Border
        {
            Background = Brushes.White,
            BorderBrush = Brush("#E0E6EE"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(18)
        };
        var calendarLayout = new Grid();
        calendarLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        calendarLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var weekHeader = new Grid();
        for (var i = 0; i < 7; i++) weekHeader.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 7; i++)
        {
            var label = new TextBlock { Text = WeekDays[i], HorizontalAlignment = HorizontalAlignment.Center, FontWeight = FontWeights.SemiBold, Foreground = Brush("#718096"), Margin = new Thickness(2, 6, 2, 10) };
            Grid.SetColumn(label, i);
            weekHeader.Children.Add(label);
        }
        calendarLayout.Children.Add(weekHeader);
        for (var i = 0; i < 7; i++) _days.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 6; i++) _days.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_days, 1);
        calendarLayout.Children.Add(_days);
        calendarCard.Child = calendarLayout;
        Grid.SetRow(calendarCard, 2);
        root.Children.Add(calendarCard);

        _selectedLabel.Margin = new Thickness(4, 14, 4, 0);
        Grid.SetRow(_selectedLabel, 3);
        root.Children.Add(_selectedLabel);
        Content = root;
        RenderMonth();
    }

    private void MoveMonth(int offset)
    {
        var targetMonth = _month + offset;
        if (targetMonth < 1) { _year--; targetMonth = 12; }
        else if (targetMonth > 12) { _year++; targetMonth = 1; }
        _month = targetMonth;
        RenderMonth();
    }

    private void GoToday()
    {
        var today = DateTime.Today;
        _selectedDate = DateOnly.FromDateTime(today);
        _year = _calendar.GetYear(today);
        _month = _calendar.GetMonth(today);
        RenderMonth();
    }

    private void RenderMonth()
    {
        _monthTitle.Text = $"{MonthNames[_month - 1]} {ToPersianDigits(_year.ToString(CultureInfo.InvariantCulture))}";
        _selectedLabel.Text = $"تاریخ انتخاب‌شده: {FormatDate(_selectedDate)}";
        _days.Children.Clear();
        var first = _calendar.ToDateTime(_year, _month, 1, 0, 0, 0, 0);
        var offset = ((int)first.DayOfWeek + 1) % 7;
        var daysInMonth = _calendar.GetDaysInMonth(_year, _month);
        var today = DateOnly.FromDateTime(DateTime.Today);

        for (var cell = 0; cell < 42; cell++)
        {
            var day = cell - offset + 1;
            if (day < 1 || day > daysInMonth)
            {
                var blank = new Border { Margin = new Thickness(3), Background = Brush("#FAFBFD"), CornerRadius = new CornerRadius(8) };
                Grid.SetRow(blank, cell / 7);
                Grid.SetColumn(blank, cell % 7);
                _days.Children.Add(blank);
                continue;
            }

            var date = DateOnly.FromDateTime(_calendar.ToDateTime(_year, _month, day, 0, 0, 0, 0));
            var isSelected = date == _selectedDate;
            var isToday = date == today;
            var button = new Button
            {
                Content = ToPersianDigits(day.ToString(CultureInfo.InvariantCulture)),
                Margin = new Thickness(3),
                MinHeight = 48,
                FontSize = 15,
                FontWeight = isSelected || isToday ? FontWeights.Bold : FontWeights.Normal,
                Foreground = isSelected ? Brushes.White : Brush("#26364D"),
                Background = isSelected ? Brush("#263957") : isToday ? Brush("#E8EFF8") : Brushes.White,
                BorderBrush = isToday && !isSelected ? Brush("#9DB2CE") : Brush("#EDF0F4"),
                BorderThickness = new Thickness(isToday ? 1.5 : 1),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = FormatDate(date)
            };
            button.Click += (_, _) =>
            {
                _selectedDate = date;
                RenderMonth();
            };
            Grid.SetRow(button, cell / 7);
            Grid.SetColumn(button, cell % 7);
            _days.Children.Add(button);
        }
    }

    private static Button ActionButton(string title, RoutedEventHandler action)
    {
        var button = new Button { Content = title, Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(4), Background = Brushes.White, BorderBrush = Brush("#D8E0EA"), Foreground = Brush("#26364D") };
        button.Click += action;
        return button;
    }

    private static string FormatDate(DateOnly date) => PersianDateFormatter.Format(date);

    private static string ToPersianDigits(string value) => value
        .Replace('0', '۰').Replace('1', '۱').Replace('2', '۲').Replace('3', '۳')
        .Replace('4', '۴').Replace('5', '۵').Replace('6', '۶').Replace('7', '۷')
        .Replace('8', '۸').Replace('9', '۹');

    private static SolidColorBrush Brush(string color) => new((Color)ColorConverter.ConvertFromString(color));
}
