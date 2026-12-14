using System.Collections.Immutable;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pencil2.Application.SettingsMin;

namespace Pencil2.App.Common.Documents;

/// <summary>
/// Shared FlowDocument institutional branding builder (letterhead + end approval/seal block).
/// Builds exclusively with BlockUIContainer (zero Section blocks) so report structural counts remain untouched.
/// </summary>
public static class FlowDocumentBrandingBuilder
{
    public const string LetterheadBlockTag = "BrandingLetterheadBlock";
    public const string ApprovalFooterBlockTag = "BrandingApprovalFooterBlock";

    internal const int SideBySideSchoolLogoWidthPx = 120;
    private const double MaxSignatureSlotWidthPx = 136;
    private const double MaxSignatureSlotHeightPx = 64;
    private static readonly SolidColorBrush LetterheadBorderBrush = CreateFrozenBrush(180, 190, 204);
    private static readonly SolidColorBrush MutedTextBrush = CreateFrozenBrush(71, 85, 105);

    private static SolidColorBrush CreateFrozenBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    public static void AddLetterhead(
        FlowDocument document,
        DocumentBrandingSnapshot branding,
        Brush? foreground = null,
        string? documentSchoolYear = null,
        string? documentRef = null,
        int? maxMinistryLogoHeightPx = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(branding);

        Brush ink = foreground ?? document.Foreground ?? Brushes.Black;
        string effectiveYear = !string.IsNullOrWhiteSpace(documentSchoolYear)
            ? documentSchoolYear.Trim()
            : branding.DocumentSchoolYear.Trim();
        string effectiveRef = !string.IsNullOrWhiteSpace(documentRef)
            ? documentRef.Trim()
            : branding.DocumentRef.Trim();

        var outer = new Border
        {
            FlowDirection = FlowDirection.RightToLeft,
            BorderBrush = LetterheadBorderBrush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(0, 0, 0, 8),
            Margin = new Thickness(0, 0, 0, 10),
        };

        var grid = new Grid { FlowDirection = FlowDirection.RightToLeft };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });

        // Column 0 (Right in RTL): Ministry/Academy/Directorate hierarchy
        var rightStack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        AddTextLine(rightStack, branding.Country, 11, FontWeights.Bold, ink);
        AddTextLine(rightStack, branding.Ministry, 10, FontWeights.Normal, ink);
        AddTextLine(rightStack, branding.Academy, 10, FontWeights.Normal, ink);
        AddTextLine(rightStack, branding.Directorate, 10, FontWeights.Normal, ink);
        Grid.SetColumn(rightStack, 0);
        grid.Children.Add(rightStack);

        // Column 1 (Center): Ministry logo only when present
        if (MinistryLogoImage.Read(branding, maxMinistryLogoHeightPx) is { } ministry)
        {
            Image ministryImg = CreateImageElement(ministry.Source, ministry.Size, "شعار الوزارة");
            ministryImg.Margin = new Thickness(10, 0, 10, 0);
            ministryImg.HorizontalAlignment = HorizontalAlignment.Center;
            ministryImg.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(ministryImg, 1);
            grid.Children.Add(ministryImg);
        }

        // Column 2 (Left in RTL): School details + optional Institution Logo
        var leftText = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
        };
        AddTextLine(leftText, branding.SchoolName, 11.5, FontWeights.Bold, ink, TextAlignment.Left);
        if (!string.IsNullOrWhiteSpace(branding.TenantMark))
        {
            // Non-production tenant mark (T28): training/demo documents must
            // never pass as production documents.
            AddTextLine(leftText, branding.TenantMark.Trim(), 10.5, FontWeights.Bold, ink, TextAlignment.Left);
        }
        if (!string.IsNullOrWhiteSpace(branding.SchoolCode))
        {
            AddTextLine(leftText, $"ر.م: {branding.SchoolCode.Trim()}", 10, FontWeights.Normal, ink, TextAlignment.Left);
        }
        if (!string.IsNullOrWhiteSpace(effectiveYear))
        {
            AddTextLine(leftText, $"سنة الوثيقة: {effectiveYear}", 10, FontWeights.Normal, ink, TextAlignment.Left);
        }
        if (!string.IsNullOrWhiteSpace(effectiveRef))
        {
            AddTextLine(leftText, $"مرجع: {effectiveRef}", 9.5, FontWeights.Normal, ink, TextAlignment.Left);
        }

        FrameworkElement left = leftText;
        if (TryCreateImageElement(branding.InstitutionLogoBytes,
            DocumentBrandingSnapshot.ResolvePixelSize(DocumentBrandingSnapshot.DefaultLogoBasePx, branding.InstitutionLogoScale),
            "شعار المؤسسة") is { } schoolImg)
        {
            left = PlaceSchoolLogo(schoolImg, leftText);
        }
        Grid.SetColumn(left, 2);
        grid.Children.Add(left);

        outer.Child = grid;
        document.Blocks.Add(new BlockUIContainer(outer) { Tag = LetterheadBlockTag });
    }

    private static Panel PlaceSchoolLogo(Image logo, StackPanel text)
    {
        if (logo.MaxWidth > SideBySideSchoolLogoWidthPx)
        {
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
            logo.HorizontalAlignment = HorizontalAlignment.Right;
            logo.Margin = new Thickness(0, 0, 0, 4);
            stack.Children.Add(logo);
            stack.Children.Add(text);
            return stack;
        }

        var dock = new DockPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        logo.Margin = new Thickness(10, 0, 0, 0);
        logo.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(logo, Dock.Left);
        dock.Children.Add(logo);
        dock.Children.Add(text);
        return dock;
    }

    public static void AddApprovalFooter(
        FlowDocument document,
        DocumentBrandingSnapshot branding,
        DateTimeOffset issueDate,
        bool? showSealOverride = null,
        Brush? foreground = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(branding);

        Brush ink = foreground ?? document.Foreground ?? Brushes.Black;
        bool showSeal = (showSealOverride ?? branding.ShowSeal) && branding.HasSeal;

        string dateText = DocumentBrandingFormatter.FormatIssueDateLine(branding, issueDate);
        string directorTitle = DocumentBrandingFormatter.FormatDirectorTitle(branding);
        string directorName = DocumentBrandingFormatter.FormatDirectorName(branding);
        Size signatureMaxSize = DocumentBrandingFormatter.ResolveSignatureSizePx(
            branding, MaxSignatureSlotWidthPx, MaxSignatureSlotHeightPx);

        var wrapper = new Border
        {
            FlowDirection = FlowDirection.RightToLeft,
            BorderBrush = LetterheadBorderBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Margin = new Thickness(0, 16, 0, 0),
            Padding = new Thickness(0, 10, 0, 0),
        };

        var root = new StackPanel { FlowDirection = FlowDirection.RightToLeft };

        var columns = new Grid { FlowDirection = FlowDirection.RightToLeft };
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Right column: City & Issue date
        var dateBlock = new TextBlock
        {
            Text = dateText,
            FontSize = 11,
            Foreground = ink,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 6, 0, 0),
        };
        Grid.SetColumn(dateBlock, 0);
        columns.Children.Add(dateBlock);

        // Center column: Seal only when toggled on AND image present
        if (showSeal && TryCreateImageElement(
            branding.SealBytes,
            DocumentBrandingSnapshot.ResolvePixelSize(DocumentBrandingSnapshot.DefaultSealBasePx, branding.SealScale),
            "طابع المؤسسة") is { } sealImg)
        {
            sealImg.HorizontalAlignment = HorizontalAlignment.Center;
            sealImg.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(sealImg, 1);
            columns.Children.Add(sealImg);
        }

        // Left column: Director Title + optional preserved Signature + Director Name
        var sigStack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            MinWidth = 140,
        };
        sigStack.Children.Add(new TextBlock
        {
            Text = directorTitle,
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            Foreground = ink,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        });

        if (branding.HasSignature && TryCreateImageElement(
            branding.SignatureBytes,
            (int)Math.Round(signatureMaxSize.Width, MidpointRounding.AwayFromZero),
            (int)Math.Round(signatureMaxSize.Height, MidpointRounding.AwayFromZero),
            "توقيع المدير") is { } sigImg)
        {
            sigImg.Margin = new Thickness(0, 4, 0, 0);
            sigImg.HorizontalAlignment = HorizontalAlignment.Center;
            sigStack.Children.Add(sigImg);
        }

        sigStack.Children.Add(new TextBlock
        {
            Text = directorName,
            FontSize = 10.5,
            Foreground = ink,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0),
        });

        Grid.SetColumn(sigStack, 2);
        columns.Children.Add(sigStack);
        root.Children.Add(columns);

        if (!string.IsNullOrWhiteSpace(branding.FooterText))
        {
            root.Children.Add(new TextBlock
            {
                Text = branding.FooterText.Trim(),
                FontSize = 9.5,
                Foreground = MutedTextBrush,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 10, 0, 0),
            });
        }

        wrapper.Child = root;
        document.Blocks.Add(new BlockUIContainer(wrapper) { Tag = ApprovalFooterBlockTag });
    }

    /// <summary>
    /// Builds an actual FlowDocument preview for Settings -> School Identity using shared letterhead/footer logic.
    /// </summary>
    public static FlowDocument BuildPreviewDocument(
        DocumentBrandingSnapshot branding,
        DateTimeOffset previewDate,
        bool showSeal)
    {
        ArgumentNullException.ThrowIfNull(branding);

        var doc = new FlowDocument
        {
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = FlowDocumentPrintHelper.ResolveDocumentFont(),
            FontSize = 11,
            Foreground = Brushes.Black,
            Background = Brushes.White,
            PageWidth = 740,
            PagePadding = new Thickness(28),
        };

        AddLetterhead(doc, branding, Brushes.Black, documentSchoolYear: branding.DocumentSchoolYear, documentRef: "PREVIEW-01");

        doc.Blocks.Add(new Paragraph(new Run("معاينة تجريبية لمظهر الوثائق الرسمية"))
        {
            TextAlignment = TextAlignment.Center,
            FontWeight = FontWeights.Bold,
            FontSize = 15,
            Margin = new Thickness(0, 6, 0, 8),
        });

        doc.Blocks.Add(new Paragraph(new Run("تعرض هذه المعاينة ترويسة المؤسسة وخيار الطابع والتذييل اعتماداً على القيم الظاهرة حالياً في الصفحة قبل الحفظ أو بعده."))
        {
            TextAlignment = TextAlignment.Center,
            Foreground = MutedTextBrush,
            FontSize = 10.5,
            Margin = new Thickness(0, 0, 0, 12),
        });

        AddApprovalFooter(doc, branding, previewDate, showSealOverride: showSeal, foreground: Brushes.Black);
        return doc;
    }

    public static BitmapImage? TryDecodeFrozenBitmap(ImmutableArray<byte> bytes)
    {
        if (bytes.IsDefaultOrEmpty)
        {
            return null;
        }

        return TryDecodeFrozenBitmap(bytes.ToArray());
    }

    public static BitmapImage? TryDecodeFrozenBitmap(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception error) when (error is IOException or FileFormatException or NotSupportedException or ArgumentException
            or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    private static Image? TryCreateImageElement(
        ImmutableArray<byte> bytes,
        int resolvedPx,
        string automationName,
        double maxSlotWidthPx = double.PositiveInfinity,
        double maxSlotHeightPx = double.PositiveInfinity) =>
        TryCreateImageElement(bytes, resolvedPx, resolvedPx, automationName, maxSlotWidthPx, maxSlotHeightPx);

    private static Image? TryCreateImageElement(
        ImmutableArray<byte> bytes,
        int resolvedWidthPx,
        int resolvedHeightPx,
        string automationName,
        double maxSlotWidthPx = double.PositiveInfinity,
        double maxSlotHeightPx = double.PositiveInfinity)
    {
        return TryDecodeFrozenBitmap(bytes) is { } source
            ? CreateImageElement(source, FitImage(source, Math.Min(maxSlotWidthPx, resolvedWidthPx), Math.Min(maxSlotHeightPx, resolvedHeightPx)), automationName)
            : null;
    }

    private static Image CreateImageElement(BitmapSource source, Size size, string automationName)
    {
        var image = new Image
        {
            Source = source,
            MaxWidth = size.Width,
            MaxHeight = size.Height,
            Stretch = Stretch.Uniform,
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        System.Windows.Automation.AutomationProperties.SetName(image, automationName);
        return image;
    }

    internal static Size FitImage(BitmapSource source, double width, double height)
    {
        if (source.Width <= 0 || source.Height <= 0 || width <= 0 || height <= 0)
        {
            return new Size(0, 0);
        }

        double scale = Math.Min(width / source.Width, height / source.Height);
        return new Size(source.Width * scale, source.Height * scale);
    }

    private static void AddTextLine(
        StackPanel stack,
        string? value,
        double fontSize,
        FontWeight weight,
        Brush foreground,
        TextAlignment alignment = TextAlignment.Right)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        stack.Children.Add(new TextBlock
        {
            Text = value.Trim(),
            FontSize = fontSize,
            FontWeight = weight,
            Foreground = foreground,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = alignment,
            Margin = new Thickness(0, 0, 0, 1.5),
        });
    }
}
