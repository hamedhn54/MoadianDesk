using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MoadianDesk.Services.AccountingAssistant;

namespace MoadianDesk.App;

public sealed class LegalKnowledgeBaseWindow : Window
{
    private readonly LegalKnowledgeBaseService _service = new();
    private readonly TextBox _filePath = new() { IsReadOnly = true, MinWidth = 330 };
    private readonly TextBox _title = new() { MinWidth = 330 };
    private readonly TextBox _authority = new() { MinWidth = 330 };
    private readonly TextBox _referenceNumber = new() { MinWidth = 330 };
    private readonly TextBox _issueDate = new() { MinWidth = 330, ToolTip = "مثلاً ۱۴۰۴/۰۸/۱۵" };
    private readonly ComboBox _validity = new() { MinWidth = 330 };
    private readonly DataGrid _documents = new()
    {
        AutoGenerateColumns = false,
        IsReadOnly = true,
        CanUserAddRows = false,
        SelectionMode = DataGridSelectionMode.Single,
        HeadersVisibility = DataGridHeadersVisibility.Column,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
        MinHeight = 210
    };
    private readonly CheckBox _allowOnlineSynthesis = new()
    {
        Content = "اجازه ارسال حداکثر ۵ گزیده مرتبط از اسناد به مدل آنلاین Kilo برای خلاصه‌سازی",
        IsChecked = LegalKnowledgeBasePrivacySettings.AllowOnlineSynthesis,
        Margin = new Thickness(0, 10, 0, 0),
        ToolTip = "فایل کامل اسناد و اطلاعات حسابداری ارسال نمی‌شود. حالت پیش‌فرض خاموش است."
    };
    private readonly TextBlock _status = new()
    {
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 10, 0, 0),
        Foreground = System.Windows.Media.Brushes.DimGray
    };

    private sealed record DocumentListItem(LegalKnowledgeDocument Document, string ValidityTitle);

    public LegalKnowledgeBaseWindow()
    {
        Title = "مدیریت منابع قوانین و مقررات";
        Width = 900;
        Height = 680;
        MinWidth = 760;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = FlowDirection.RightToLeft;
        Background = System.Windows.Media.Brushes.White;

        _validity.Items.Add(new ComboBoxItem { Content = "بررسی‌نشده", Tag = LegalDocumentValidity.Unknown });
        _validity.Items.Add(new ComboBoxItem { Content = "معتبر / جاری", Tag = LegalDocumentValidity.Active });
        _validity.Items.Add(new ComboBoxItem { Content = "اصلاح‌شده", Tag = LegalDocumentValidity.Amended });
        _validity.Items.Add(new ComboBoxItem { Content = "لغوشده / منسوخ", Tag = LegalDocumentValidity.Repealed });
        _validity.Items.Add(new ComboBoxItem { Content = "پیش‌نویس", Tag = LegalDocumentValidity.Draft });
        _validity.SelectedIndex = 0;

        _documents.Columns.Add(new DataGridTextColumn { Header = "عنوان سند", Binding = new System.Windows.Data.Binding("Document.Title"), Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        _documents.Columns.Add(new DataGridTextColumn { Header = "مرجع صادرکننده", Binding = new System.Windows.Data.Binding("Document.Authority"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _documents.Columns.Add(new DataGridTextColumn { Header = "شماره / شناسه", Binding = new System.Windows.Data.Binding("Document.ReferenceNumber"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _documents.Columns.Add(new DataGridTextColumn { Header = "تاریخ", Binding = new System.Windows.Data.Binding("Document.IssueDateLabel"), Width = new DataGridLength(110) });
        _documents.Columns.Add(new DataGridTextColumn { Header = "وضعیت اعتبار", Binding = new System.Windows.Data.Binding("ValidityTitle"), Width = new DataGridLength(120) });
        _documents.Columns.Add(new DataGridTextColumn { Header = "قطعات متنی", Binding = new System.Windows.Data.Binding("Document.ChunkCount"), Width = new DataGridLength(85) });
        _documents.SelectionChanged += (_, _) => LoadSelectedDocument();

        var root = new DockPanel { Margin = new Thickness(18) };
        var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        heading.Children.Add(new TextBlock
        {
            Text = "پایگاه دانش قوانین و مقررات",
            FontSize = 21,
            FontWeight = FontWeights.Bold,
            Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(32, 51, 75))
        });
        heading.Children.Add(new TextBlock
        {
            Text = "اسناد در همین رایانه نگهداری و جست‌وجو می‌شوند. وضعیت اعتبار را فقط پس از بررسی منبع مشخص کن.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 5, 0, 0),
            Foreground = System.Windows.Media.Brushes.DimGray
        });
        DockPanel.SetDock(heading, Dock.Top);
        root.Children.Add(heading);

        var bottom = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        var metadata = new Grid();
        metadata.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        metadata.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metadata.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        AddField(metadata, 0, "فایل منبع", _filePath);
        var browse = new Button { Content = "انتخاب فایل", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(8, 2, 0, 2) };
        browse.Click += Browse_Click;
        Grid.SetRow(browse, 0);
        Grid.SetColumn(browse, 2);
        metadata.Children.Add(browse);
        AddField(metadata, 1, "عنوان سند", _title);
        AddField(metadata, 2, "مرجع صادرکننده", _authority);
        AddField(metadata, 3, "شماره / شناسه سند", _referenceNumber);
        AddField(metadata, 4, "تاریخ صدور", _issueDate);
        AddField(metadata, 5, "وضعیت اعتبار", _validity);

        bottom.Children.Add(metadata);
        var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        var add = new Button { Content = "افزودن سند جدید", Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 7, 0) };
        add.Click += Add_Click;
        var update = new Button { Content = "ذخیره مشخصات سند انتخاب‌شده", Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 7, 0) };
        update.Click += Update_Click;
        var delete = new Button { Content = "حذف سند انتخاب‌شده", Padding = new Thickness(14, 7, 14, 7) };
        delete.Click += Delete_Click;
        actions.Children.Add(add);
        actions.Children.Add(update);
        actions.Children.Add(delete);
        bottom.Children.Add(actions);
        _allowOnlineSynthesis.Checked += (_, _) => SavePrivacySetting(true);
        _allowOnlineSynthesis.Unchecked += (_, _) => SavePrivacySetting(false);
        bottom.Children.Add(_allowOnlineSynthesis);
        bottom.Children.Add(_status);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);

        root.Children.Add(_documents);
        Content = root;

        Loaded += async (_, _) => await RefreshAsync();
    }

    private static void AddField(Grid grid, int row, string label, Control control)
    {
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var labelBlock = new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 4),
            Foreground = System.Windows.Media.Brushes.DimGray
        };
        Grid.SetRow(labelBlock, row);
        Grid.SetColumn(labelBlock, 0);
        grid.Children.Add(labelBlock);

        control.Margin = new Thickness(0, 3, 0, 3);
        control.Padding = new Thickness(7, 5, 7, 5);
        Grid.SetRow(control, row);
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
    }

    private void Browse_Click(object? sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "انتخاب سند قانونی",
            Filter = "اسناد پشتیبانی‌شده|*.pdf;*.docx;*.xlsx;*.txt;*.md|PDF|*.pdf|Word|*.docx|Excel|*.xlsx|متن|*.txt;*.md",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;
        _filePath.Text = dialog.FileName;
        if (string.IsNullOrWhiteSpace(_title.Text))
            _title.Text = Path.GetFileNameWithoutExtension(dialog.FileName);
    }

    private async void Add_Click(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_filePath.Text))
        {
            _status.Text = "ابتدا فایل منبع را انتخاب کن.";
            return;
        }

        try
        {
            SetBusy(true, "در حال استخراج و ایندکس متن سند...");
            var result = await _service.ImportAsync(
                _filePath.Text,
                _title.Text,
                _authority.Text,
                _referenceNumber.Text,
                _issueDate.Text,
                SelectedValidity());
            await RefreshAsync(result.Document.Id);
            _status.Text = result.AlreadyImported
                ? "این فایل قبلاً به پایگاه دانش اضافه شده است؛ نسخه تکراری ذخیره نشد."
                : $"سند «{result.Document.Title}» با موفقیت اضافه شد. {result.Document.ChunkCount:N0} قطعه متنی برای جست‌وجو آماده است.";
        }
        catch (Exception ex)
        {
            _status.Text = "افزودن سند انجام نشد: " + ex.Message;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void Update_Click(object? sender, RoutedEventArgs e)
    {
        if (_documents.SelectedItem is not DocumentListItem selected)
        {
            _status.Text = "برای ویرایش مشخصات، ابتدا یک سند را انتخاب کن.";
            return;
        }

        try
        {
            SetBusy(true, "در حال ذخیره مشخصات سند...");
            var updated = await _service.UpdateMetadataAsync(
                selected.Document.Id,
                _title.Text,
                _authority.Text,
                _referenceNumber.Text,
                _issueDate.Text,
                SelectedValidity());
            await RefreshAsync(selected.Document.Id);
            _status.Text = updated ? "مشخصات سند به‌روزرسانی شد." : "سند موردنظر پیدا نشد.";
        }
        catch (Exception ex)
        {
            _status.Text = "ذخیره مشخصات انجام نشد: " + ex.Message;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void Delete_Click(object? sender, RoutedEventArgs e)
    {
        if (_documents.SelectedItem is not DocumentListItem selected) return;
        var confirm = MessageBox.Show(
            this,
            $"سند «{selected.Document.Title}» و نسخه محلی فایل آن از پایگاه دانش حذف شود؟",
            "تأیید حذف سند",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            SetBusy(true, "در حال حذف سند...");
            await _service.DeleteAsync(selected.Document.Id);
            ClearFields();
            await RefreshAsync();
            _status.Text = "سند از پایگاه دانش حذف شد.";
        }
        catch (Exception ex)
        {
            _status.Text = "حذف سند انجام نشد: " + ex.Message;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task RefreshAsync(Guid? selectedId = null)
    {
        var documents = await _service.GetDocumentsAsync();
        _documents.ItemsSource = documents.Select(document =>
            new DocumentListItem(document, ValidityTitle(document.Validity))).ToList();
        if (selectedId.HasValue)
        {
            _documents.SelectedItem = ((IEnumerable<DocumentListItem>)_documents.ItemsSource)
                .FirstOrDefault(x => x.Document.Id == selectedId.Value);
        }
        _status.Text = $"تعداد اسناد ثبت‌شده: {documents.Count:N0}. منابع به‌صورت محلی نگهداری می‌شوند.";
    }

    private void LoadSelectedDocument()
    {
        if (_documents.SelectedItem is not DocumentListItem selected) return;
        _title.Text = selected.Document.Title;
        _authority.Text = selected.Document.Authority;
        _referenceNumber.Text = selected.Document.ReferenceNumber;
        _issueDate.Text = selected.Document.IssueDateLabel;
        _validity.SelectedItem = _validity.Items
            .OfType<ComboBoxItem>()
            .FirstOrDefault(item => item.Tag is LegalDocumentValidity validity &&
                                    validity == selected.Document.Validity);
        _filePath.Clear();
    }

    private LegalDocumentValidity SelectedValidity() =>
        (_validity.SelectedItem as ComboBoxItem)?.Tag is LegalDocumentValidity validity
            ? validity
            : LegalDocumentValidity.Unknown;

    private void ClearFields()
    {
        _filePath.Clear();
        _title.Clear();
        _authority.Clear();
        _referenceNumber.Clear();
        _issueDate.Clear();
        _validity.SelectedIndex = 0;
    }

    private void SavePrivacySetting(bool enabled)
    {
        try
        {
            LegalKnowledgeBasePrivacySettings.AllowOnlineSynthesis = enabled;
            _status.Text = enabled
                ? "خلاصه‌سازی آنلاین فعال شد؛ فقط گزیده‌های مرتبط ارسال می‌شوند."
                : "ارسال گزیده‌های اسناد به مدل آنلاین غیرفعال شد.";
        }
        catch (Exception ex)
        {
            _status.Text = "ذخیره تنظیم حریم خصوصی انجام نشد: " + ex.Message;
        }
    }

    private void SetBusy(bool busy, string? message = null)
    {
        IsEnabled = !busy;
        if (!string.IsNullOrWhiteSpace(message)) _status.Text = message;
    }

    private static string ValidityTitle(LegalDocumentValidity validity) => validity switch
    {
        LegalDocumentValidity.Active => "معتبر / جاری",
        LegalDocumentValidity.Amended => "اصلاح‌شده",
        LegalDocumentValidity.Repealed => "لغوشده / منسوخ",
        LegalDocumentValidity.Draft => "پیش‌نویس",
        _ => "بررسی‌نشده"
    };
}
