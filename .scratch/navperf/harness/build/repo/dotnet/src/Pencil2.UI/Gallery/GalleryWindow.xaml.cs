using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Pencil2.UI.Controls;
using Pencil2.UI.Theming;

namespace Pencil2.UI.Gallery;

/// <summary>
/// Development-only showcase of every token, style and component. Open it from the shell with
/// Ctrl+Shift+G in a Debug build. It reads the live application resources, so the theme toggle
/// proves that DynamicResource consumers repaint.
/// </summary>
public partial class GalleryWindow : Window, INotifyPropertyChanged
{
    private readonly ThemeManager _themes;

    public GalleryWindow()
        : this(null)
    {
    }

    public GalleryWindow(ThemeManager? themes)
    {
        _themes = themes ?? new ThemeManager();
        DismissToastCommand = new GalleryCommand(parameter =>
        {
            if (parameter is GalleryToast toast)
            {
                Toasts.Remove(toast);
            }
        });
        PageCommand = new GalleryCommand(static _ => { });
        IconSamples = BuildIcons();
        GridRows = BuildRows();
        StatCards = BuildStatCards();

        InitializeComponent();
        DataContext = this;
        _themes.Apply(System.Windows.Application.Current?.Resources);
        RefreshThemeDependent();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<ColorSample> ColorSamples { get; private set; } = [];

    public IReadOnlyList<ContrastSample> ContrastSamples { get; private set; } = [];

    public IReadOnlyList<IconSample> IconSamples { get; }

    public IReadOnlyList<GridRowSample> GridRows { get; }

    public IReadOnlyList<StatCardData> StatCards { get; }

    public ObservableCollection<GalleryToast> Toasts { get; } = [];

    public ICommand DismissToastCommand { get; }

    public ICommand PageCommand { get; }

    public string ThemeStatus => _themes.Current == AppTheme.Dark ? "المظهر: داكن" : "المظهر: فاتح";

    private static IReadOnlyList<IconSample> BuildIcons() =>
    [
        new("Search", Icons.Search),
        new("Refresh", Icons.Refresh),
        new("Add", Icons.Add),
        new("Filter", Icons.Filter),
        new("Edit", Icons.Edit),
        new("Close", Icons.Close),
        new("Delete", Icons.Delete),
        new("More", Icons.More),
        new("Save", Icons.Save),
        new("Menu", Icons.Menu),
        new("Print", Icons.Print),
        new("Settings", Icons.Settings),
        new("Import", Icons.Import),
        new("People", Icons.People),
        new("Export", Icons.Export),
        new("Calendar", Icons.Calendar),
        new("Document", Icons.Document),
        new("Theme", Icons.Theme),
        new("Info", Icons.Info),
        new("Warning", Icons.Warning),
        new("Error", Icons.Error),
        new("Success", Icons.Success),
        new("CheckMark", Icons.CheckMark),
        new("ChevronDown", Icons.ChevronDown),
        new("ChevronUp", Icons.ChevronUp),
        new("Next", Icons.Next),
        new("Previous", Icons.Previous),
        new("Back", Icons.Back),
        new("Forward", Icons.Forward),
    ];

    private static IReadOnlyList<GridRowSample> BuildRows() =>
    [
        new("A123456789", "أمينة العلوي", "12/03/2010", "16.75"),
        new("B987654321", "يوسف بنعمر", "04/09/2009", "13.50"),
        new("C456789123", "سلمى الإدريسي", "21/06/2010", "9.75"),
        new("D741852963", "مهدي التازي", "17/01/2009", "18.00"),
        new("E369258147", "نور الهدى المالكي", "08/11/2010", "11.25"),
    ];

    private static IReadOnlyList<StatCardData> BuildStatCards() =>
    [
        new(Icons.People, "842", "التلاميذ", "السنة الدراسية الحالية", StatSeverity.Primary),
        new(Icons.CheckMark, "96%", "الحضور", "هذا الشهر", StatSeverity.Success),
        new(Icons.Warning, "18", "غياب غير مبرر", "يتطلب متابعة", StatSeverity.Warning),
        new(Icons.Document, "24", "ملفات ناقصة", "وثائق التلميذ", StatSeverity.Danger),
    ];

    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        _themes.Toggle();
        RefreshThemeDependent();
    }

    private void RefreshThemeDependent()
    {
        ColorSamples = BuildColorSamples();
        ContrastSamples = BuildContrastSamples();
        OnPropertyChanged(nameof(ColorSamples));
        OnPropertyChanged(nameof(ContrastSamples));
        OnPropertyChanged(nameof(ThemeStatus));
    }

    private static IReadOnlyList<ColorSample> BuildColorSamples() =>
    [
        new("الخلفية", "Pencil.Background", Brush("Pencil.Background")),
        new("السطح", "Pencil.Surface", Brush("Pencil.Surface")),
        new("سطح بديل", "Pencil.SurfaceAlt", Brush("Pencil.SurfaceAlt")),
        new("شريط الجانب", "Pencil.Sidebar", Brush("Pencil.Sidebar")),
        new("ثانوي قديم", "Pencil.Secondary", Brush("Pencil.Secondary")),
        new("الحد", "Pencil.Border", Brush("Pencil.Border")),
        new("حد قوي", "Pencil.BorderStrong", Brush("Pencil.BorderStrong")),
        new("النص الأساسي", "Pencil.TextMain", Brush("Pencil.TextMain")),
        new("النص الثانوي", "Pencil.TextMuted", Brush("Pencil.TextMuted")),
        new("النص الخافت", "Pencil.TextLight", Brush("Pencil.TextLight")),
        new("الأساسي", "Pencil.Primary", Brush("Pencil.Primary")),
        new("الأساسي الداكن", "Pencil.PrimaryDark", Brush("Pencil.PrimaryDark")),
        new("الأساسي الفاتح", "Pencil.PrimaryLight", Brush("Pencil.PrimaryLight")),
        new("ضباب أساسي", "Pencil.PrimaryMist", Brush("Pencil.PrimaryMist")),
        new("فوق الأساسي", "Pencil.OnPrimary", Brush("Pencil.OnPrimary")),
        new("النجاح", "Pencil.Success", Brush("Pencil.Success")),
        new("التحذير", "Pencil.Warning", Brush("Pencil.Warning")),
        new("الخطر", "Pencil.Danger", Brush("Pencil.Danger")),
        new("المعلومات", "Pencil.Info", Brush("Pencil.Info")),
        new("محايد", "Pencil.Neutral", Brush("Pencil.Neutral")),
        new("خلفية النجاح", "Pencil.SuccessSoft", Brush("Pencil.SuccessSoft")),
        new("خلفية التحذير", "Pencil.WarningSoft", Brush("Pencil.WarningSoft")),
        new("خلفية الخطر", "Pencil.DangerSoft", Brush("Pencil.DangerSoft")),
        new("خلفية المعلومات", "Pencil.InfoSoft", Brush("Pencil.InfoSoft")),
        new("درجة ممتاز", "Pencil.GradeExcellent", Brush("Pencil.GradeExcellent")),
        new("درجة جيد", "Pencil.GradeGood", Brush("Pencil.GradeGood")),
        new("درجة متوسط", "Pencil.GradeAverage", Brush("Pencil.GradeAverage")),
        new("درجة ضعيف", "Pencil.GradePoor", Brush("Pencil.GradePoor")),
        new("تصدير", "Pencil.Export", Brush("Pencil.Export")),
        new("حلقة التركيز", "Pencil.FocusRing", Brush("Pencil.FocusRing")),
        new("الطبقة المعتمة", "Pencil.Overlay", Brush("Pencil.Overlay")),
    ];

    private static IReadOnlyList<ContrastSample> BuildContrastSamples() =>
    [
        Contrast("النص الأساسي على السطح", "Pencil.TextMain", "Pencil.Surface", 4.5),
        Contrast("النص الثانوي على السطح", "Pencil.TextMuted", "Pencil.Surface", 4.5),
        Contrast("النص الخافت على السطح", "Pencil.TextLight", "Pencil.Surface", 4.5),
        Contrast("الأساسي على السطح", "Pencil.Primary", "Pencil.Surface", 4.5),
        Contrast("الأساسي على الخلفية", "Pencil.Primary", "Pencil.Background", 4.5),
        Contrast("فوق الأساسي على الأساسي", "Pencil.OnPrimary", "Pencil.Primary", 4.5),
        Contrast("النص الأساسي على شريط الجانب", "Pencil.TextMain", "Pencil.Sidebar", 4.5),
        Contrast("النص الأساسي على التحديد", "Pencil.TextMain", "Pencil.PrimaryMist", 4.5),
        Contrast("النجاح على خلفيته", "Pencil.Success", "Pencil.SuccessSoft", 4.5),
        Contrast("التحذير على خلفيته", "Pencil.Warning", "Pencil.WarningSoft", 4.5),
        Contrast("الخطر على خلفيته", "Pencil.Danger", "Pencil.DangerSoft", 4.5),
        Contrast("المعلومات على خلفيتها", "Pencil.Info", "Pencil.InfoSoft", 4.5),
        Contrast("حد الإدخال على السطح", "Pencil.BorderStrong", "Pencil.Surface", 3.0),
    ];

    private static ContrastSample Contrast(string name, string foregroundKey, string backgroundKey, double minimum)
    {
        Color background = ResolveColor(backgroundKey);
        if (background.A < 255)
        {
            background = Composite(background, ResolveColor("Pencil.Surface"));
        }

        Color foreground = ResolveColor(foregroundKey);
        if (foreground.A < 255)
        {
            foreground = Composite(foreground, background);
        }

        double ratio = ContrastRatio(foreground, background);
        string ratioText = ratio.ToString("0.0", CultureInfo.CurrentCulture) + ":1";
        string requirement = ">= " + minimum.ToString("0.0", CultureInfo.CurrentCulture) + ":1";
        return new ContrastSample(name, new SolidColorBrush(foreground), new SolidColorBrush(background),
            ratioText, requirement, ratio >= minimum);
    }

    private static Brush Brush(string key) =>
        System.Windows.Application.Current?.TryFindResource(key) as Brush ?? Brushes.Transparent;

    private static Color ResolveColor(string key) => Brush(key) is SolidColorBrush solid
        ? solid.Color
        : Colors.Transparent;

    private static Color Composite(Color foreground, Color background)
    {
        double alpha = foreground.A / 255.0;
        return Color.FromRgb(
            Mix(foreground.R, background.R, alpha),
            Mix(foreground.G, background.G, alpha),
            Mix(foreground.B, background.B, alpha));
    }

    private static byte Mix(byte foreground, byte background, double alpha) =>
        (byte)Math.Clamp(Math.Round((foreground * alpha) + (background * (1 - alpha))), 0, 255);

    private static double ContrastRatio(Color first, Color second)
    {
        double a = Luminance(first);
        double b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static double Luminance(Color color) =>
        (0.2126 * Channel(color.R)) + (0.7152 * Channel(color.G)) + (0.0722 * Channel(color.B));

    private static double Channel(byte value)
    {
        double channel = value / 255.0;
        return channel <= 0.03928 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
    }

    private void InfoDialog_Click(object sender, RoutedEventArgs e) =>
        ShowSampleDialog(
            "معلومة",
            "تم تحديث بيانات المؤسسة بنجاح.",
            null,
            DialogSeverity.Info,
            [new DialogButton(UiText.Close, IsDefault: true, IsCancel: true)]);

    private void WarningDialog_Click(object sender, RoutedEventArgs e) =>
        ShowSampleDialog(
            "تأكيد المتابعة",
            "بعض الصفوف تحتوي على بيانات ناقصة. هل تريد المتابعة؟",
            "يمكنك إكمال البيانات لاحقا من صفحة التلاميذ.",
            DialogSeverity.Warning,
            [
                new DialogButton("متابعة", Primary: true, IsDefault: true),
                new DialogButton(UiText.Cancel, IsCancel: true),
            ]);

    private void DangerDialog_Click(object sender, RoutedEventArgs e) =>
        ShowSampleDialog(
            "حذف بيانات الاستيراد",
            "سيتم حذف كل بيانات الاستيراد الحالية نهائيا. لا يمكن التراجع.",
            "تُحفظ النسخة الاحتياطية تلقائيا قبل الحذف.",
            DialogSeverity.Danger,
            [
                new DialogButton("حذف نهائي", Danger: true, IsDefault: true),
                new DialogButton(UiText.Cancel, IsCancel: true),
            ]);

    private void InputDialog_Click(object sender, RoutedEventArgs e) =>
        ShowSampleDialog(
            "سبب التعديل",
            "أدخل سببا مختصرا قبل حفظ التعديل.",
            null,
            DialogSeverity.Info,
            [
                new DialogButton("حفظ", Primary: true, IsDefault: true),
                new DialogButton(UiText.Cancel, IsCancel: true),
            ],
            requireInput: true,
            inputPlaceholder: "مثال: تصحيح تاريخ الازدياد");

    private void ActionDialog_Click(object sender, RoutedEventArgs e) =>
        ShowSampleDialog(
            "خيارات التقرير",
            "اختر الإجراء المطلوب على التقرير الحالي.",
            null,
            DialogSeverity.Info,
            [
                new DialogButton("تصدير", Primary: true, IsDefault: true),
                new DialogButton("نسخ الملخص"),
                new DialogButton(UiText.Cancel, IsCancel: true),
            ]);

    private void ShowSampleDialog(
        string title,
        string message,
        string? detail,
        DialogSeverity severity,
        IReadOnlyList<DialogButton> buttons,
        bool requireInput = false,
        string? inputPlaceholder = null)
    {
        var dialog = new DialogWindow
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        dialog.Configure(title, message, detail, severity, wide: false, buttons, requireInput, inputPlaceholder);
        dialog.ShowDialog();

        DialogResultText.Text = dialog.SelectedButtonIndex < 0
            ? "أُلغي الحوار (Esc أو زر الإلغاء)."
            : "تم اختيار الزر رقم " + (dialog.SelectedButtonIndex + 1).ToString(CultureInfo.CurrentCulture) + ".";
        if (requireInput && dialog.SelectedButtonIndex >= 0)
        {
            DialogResultText.Text += " النص: " + dialog.InputText;
        }
    }

    private void InfoToast_Click(object sender, RoutedEventArgs e) =>
        AddToast("تم تحديث القائمة.", "Info");

    private void SuccessToast_Click(object sender, RoutedEventArgs e) =>
        AddToast("تم حفظ التعديلات بنجاح.", "Success");

    private void WarningToast_Click(object sender, RoutedEventArgs e) =>
        AddToast("بعض الصفوف تحتاج إلى مراجعة.", "Warning");

    private void DangerToast_Click(object sender, RoutedEventArgs e) =>
        AddToast("تعذر حفظ الملف. تحقق من الصلاحيات.", "Error");

    private void AddToast(string message, string severity)
    {
        Toasts.Add(new GalleryToast(message, severity));
        while (Toasts.Count > 4)
        {
            Toasts.RemoveAt(0);
        }
    }

    private void OpenDrawer_Click(object sender, RoutedEventArgs e) => DrawerSample.IsOpen = true;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private sealed class GalleryCommand(Action<object?> execute) : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => execute(parameter);
    }
}

public sealed record ColorSample(string Name, string Key, Brush Brush);

public sealed record ContrastSample(
    string Name,
    Brush Foreground,
    Brush Background,
    string Ratio,
    string Requirement,
    bool Pass)
{
    public string Status => Pass ? "مطابق" : "غير مطابق";
}

public sealed record IconSample(string Name, string Glyph);

public sealed record GridRowSample(string Code, string Name, string BirthDate, string Average);

public sealed record GalleryToast(string Message, string Severity);
