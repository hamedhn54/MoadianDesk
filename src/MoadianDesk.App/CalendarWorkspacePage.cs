using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using MoadianDesk.Core.Formatting;

namespace MoadianDesk.App;

public sealed class CalendarWorkspacePage : WorkspacePage
{
    private static readonly PersianCalendar Calendar = new();
    private static readonly string[] MonthNames =
    [
        "فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور",
        "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند"
    ];
    private static readonly string[] WeekDays =
        ["شنبه", "یکشنبه", "دوشنبه", "سه‌شنبه", "چهارشنبه", "پنجشنبه", "جمعه"];

    private readonly Grid _daysGrid = new();
    private readonly TextBlock _monthTitle = new();
    private readonly TextBlock _selectedDate = new();
    private DateOnly _today = DateOnly.FromDateTime(DateTime.Today);
    private DateOnly _selected = DateOnly.FromDateTime(DateTime.Today);
    private int _year;
    private int _month;

    public CalendarWorkspacePage()
    {
        FlowDirection = FlowDirection.RightToLeft;
        Background = BrushResource("Brush.Canvas");
        var now = _today.ToDateTime(TimeOnly.MinValue);
        _year = Calendar.GetYear(now);
        _month = Calendar.GetMonth(now);

        var root = new Grid { Margin = new Thickness(28) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
        heading.Children.Add(new TextBlock
        {
            Text = "تقویم شمسی", FontSize = 24, FontWeight = FontWeights.Bold,
            Foreground = BrushResource("Brush.Text")
        });
        heading.Children.Add(new TextBlock
        {
            Text = "نمایش ماهانه و انتخاب روز موردنظر", FontSize = 12,
            Foreground = BrushResource("Brush.Muted"), Margin = new Thickness(0, 6, 0, 0)
        });
        root.Children.Add(heading);

        var toolbar = new Border
        {
            Background = BrushResource("Brush.Surface"), BorderBrush = BrushResource("Brush.Border"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14), Margin = new Thickness(0, 0, 0, 14)
        };
        var toolbarGrid = new Grid();
        toolbarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var navigation = new StackPanel { Orientation = Orientation.Horizontal };
        navigation.Children.Add(CreateActionButton("ماه قبل", (_, _) => MoveMonth(-1)));
        navigation.Children.Add(CreateActionButton("ماه بعد", (_, _) => MoveMonth(1)));
        Grid.SetColumn(navigation, 0);
        toolbarGrid.Children.Add(navigation);
        _monthTitle.FontSize = 17;
        _monthTitle.FontWeight = FontWeights.SemiBold;
        _monthTitle.Foreground = BrushResource("Brush.Text");
        _monthTitle.VerticalAlignment = VerticalAlignment.Center;
        _monthTitle.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetColumn(_monthTitle, 1);
        toolbarGrid.Children.Add(_monthTitle);
        var todayButton = CreateActionButton("رفتن به امروز", (_, _) =>
        {
            _today = DateOnly.FromDateTime(DateTime.Today);
            _selected = _today;
            var date = _today.ToDateTime(TimeOnly.MinValue);
            _year = Calendar.GetYear(date);
            _month = Calendar.GetMonth(date);
            RenderMonth();
        });
        Grid.SetColumn(todayButton, 2);
        toolbarGrid.Children.Add(todayButton);
        toolbar.Child = toolbarGrid;
        Grid.SetRow(toolbar, 1);
        root.Children.Add(toolbar);

        for (var i = 0; i < 7; i++)
            _daysGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < 7; i++)
            _daysGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var calendarCard = new Border
        {
            Background = BrushResource("Brush.Surface"), BorderBrush = BrushResource("Brush.Border"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12), Child = _daysGrid
        };
        Grid.SetRow(calendarCard, 2);
        root.Children.Add(calendarCard);

        _selectedDate.FontSize = 13;
        _selectedDate.FontWeight = FontWeights.SemiBold;
        _selectedDate.Foreground = BrushResource("Brush.Text");
        _selectedDate.Margin = new Thickness(4, 14, 4, 0);
        Grid.SetRow(_selectedDate, 3);
        root.Children.Add(_selectedDate);

        Content = root;
        RenderMonth();
    }

    private void MoveMonth(int offset)
    {
        _month += offset;
        if (_month < 1) { _month = 12; _year--; }
        else if (_month > 12) { _month = 1; _year++; }
        RenderMonth();
    }

    private void RenderMonth()
    {
        var monthStart = DateOnly.FromDateTime(Calendar.ToDateTime(_year, _month, 1, 0, 0, 0, 0));
        var jalaliYear = PersianDateFormatter.Format(monthStart).Split('/')[0];
        _monthTitle.Text = $"{MonthNames[_month - 1]} {jalaliYear}";
        _daysGrid.Children.Clear();
        _daysGrid.RowDefinitions.Clear();
        for (var i = 0; i < 7; i++)
            _daysGrid.RowDefinitions.Add(new RowDefinition { Height = i == 0 ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });

        for (var column = 0; column < 7; column++)
        {
            var label = new TextBlock
            {
                Text = WeekDays[column], HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold,
                Foreground = BrushResource("Brush.Muted"), Margin = new Thickness(3, 8, 3, 12)
            };
            Grid.SetRow(label, 0); Grid.SetColumn(label, column); _daysGrid.Children.Add(label);
        }

        var first = Calendar.ToDateTime(_year, _month, 1, 0, 0, 0, 0);
        var offset = ((int)first.DayOfWeek + 1) % 7;
        var count = Calendar.GetDaysInMonth(_year, _month);
        for (var cell = 0; cell < 42; cell++)
        {
            var day = cell - offset + 1;
            var button = new Button
            {
                Margin = new Thickness(3), Padding = new Thickness(4),
                BorderThickness = new Thickness(1), Cursor = Cursors.Hand,
                Background = Brushes.Transparent, BorderBrush = BrushResource("Brush.Border"),
                Foreground = BrushResource("Brush.Text"), IsEnabled = day >= 1 && day <= count
            };
            if (button.IsEnabled)
            {
                var date = DateOnly.FromDateTime(Calendar.ToDateTime(_year, _month, day, 0, 0, 0, 0));
                var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                label.Children.Add(new TextBlock
                {
                    Text = PersianDateFormatter.Format(date).Split('/')[2],
                    HorizontalAlignment = HorizontalAlignment.Center, FontSize = 15,
                    FontWeight = date == _today ? FontWeights.Bold : FontWeights.Normal
                });
                if (date == _today)
                    label.Children.Add(new TextBlock { Text = "امروز", FontSize = 9, HorizontalAlignment = HorizontalAlignment.Center });
                button.Content = label;
                if (date == _today)
                {
                    button.Background = new SolidColorBrush(Color.FromRgb(225, 239, 235));
                    button.BorderBrush = new SolidColorBrush(Color.FromRgb(76, 141, 131));
                }
                if (date == _selected)
                {
                    button.BorderThickness = new Thickness(2);
                    button.BorderBrush = BrushResource("Brush.Navy");
                }
                button.Tag = date;
                button.Click += Day_Click;
            }
            else
                button.BorderThickness = new Thickness(0);

            var row = 1 + cell / 7;
            var column = cell % 7;
            Grid.SetRow(button, row); Grid.SetColumn(button, column);
            _daysGrid.Children.Add(button);
        }

        _selectedDate.Text = $"تاریخ انتخاب‌شده: {PersianDateFormatter.Format(_selected)}";
    }

    private void Day_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DateOnly date }) return;
        _selected = date;
        RenderMonth();
    }

    private static Button CreateActionButton(string text, RoutedEventHandler click)
    {
        var button = new Button
        {
            Content = text, Padding = new Thickness(13, 7, 13, 7),
            Margin = new Thickness(3, 0, 3, 0), Background = BrushResource("Brush.Navy"),
            Foreground = Brushes.White, BorderThickness = new Thickness(0),
            FontSize = 11, FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand
        };
        button.Click += click;
        return button;
    }

    private static Brush BrushResource(string key) => (Brush)Application.Current.FindResource(key);
}