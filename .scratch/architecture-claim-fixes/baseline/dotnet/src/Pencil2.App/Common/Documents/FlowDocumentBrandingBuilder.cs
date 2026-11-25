using System.Collections.Immutable;
using System.Globalization;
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

    private const double MaxHeaderLogoSlotPx = 128;
    private const double MaxSealSlotPx = 128;
    private const double MaxSignatureSlotWidthPx = 136;
    private const double MaxSignatureSlotHeightPx = 64;

    public static void AddLetterhead(
        FlowDocument document,
        DocumentBrandingSnapshot branding,
        Brush? foreground = null,
        string? documentSchoolYear = null,
        string? documentRef = null)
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
            BorderBrush = new SolidColorBrush(Color.FromRgb(180, 190, 204)),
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
        if (branding.HasMinistryLogo && TryCreateImageElement(
            branding.MinistryLogoBytes,
            DocumentBrandingSnapshot.DefaultLogoBasePx,
            branding.MinistryLogoScale,
            MaxHeaderLogoSlotPx,
            MaxHeaderLogoSlotPx,
            "شعار الوزارة") is { } ministryImg)
        {
            ministryImg.Margin = new Thickness(10, 0, 10, 0);
            ministryImg.HorizontalAlignment = HorizontalAlignment.Center;
            ministryImg.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(ministryImg, 1);
            grid.Children.Add(ministryImg);
        }

        // Column 2 (Left in RTL): School details + optional Institution Logo
        var leftPanel = new DockPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            LastChildFill = true,
        };

        if (branding.HasInstitutionLogo && TryCreateImageElement(
            branding.InstitutionLogoBytes,
            DocumentBrandingSnapshot.DefaultLogoBasePx,
            branding.InstitutionLogoScale,
            MaxHeaderLogoSlotPx,
            MaxHeaderLogoSlotPx,
            "شعار المؤسسة") is { } schoolImg)
        {
            schoolImg.Margin = new Thickness(10, 0, 0, 0);
            schoolImg.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(schoolImg, Dock.Left);
            leftPanel.Children.Add(schoolImg);
        }

        var leftText = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
        };
        AddTextLine(leftText, branding.SchoolName, 11.5, FontWeights.Bold, ink, TextAlignment.Left);
        if (!string.IsNullOrWhiteSpace(branding.SchoolCode))
        {
            AddTextLine(leftText, $"ر.م: {branding.SchoolCode.Trim()}", 10, FontWeights.Normal, ink, TextAlignment.Left);
        }
        if (!string.IsNullOrWhiteSpace(effectiveYear))
        {
            AddTextLine(leftText, $"السنة الدراسية: {effectiveYear}", 10, FontWeights.Normal, ink, TextAlignment.Left);
        }
        if (!string.IsNullOrWhiteSpace(effectiveRef))
        {
            AddTextLine(leftText, $"مرجع: {effectiveRef}", 9.5, FontWeights.Normal, ink, TextAlignment.Left);
        }

        leftPanel.Children.Add(leftText);
        Grid.SetColumn(leftPanel, 2);
        grid.Children.Add(leftPanel);

        outer.Child = grid;
        document.Blocks.Add(new BlockUIContainer(outer) { Tag = LetterheadBlockTag });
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

        string formattedDate = issueDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        string dateText = string.IsNullOrWhiteSpace(branding.City)
            ? $"في {formattedDate}"
            : $"حُرر بـ: {branding.City.Trim()}، في {formattedDate}";
        string directorTitle = string.IsNullOrWhiteSpace(branding.DirectorTitle)
            ? "مدير(ة) المؤسسة"
            : branding.DirectorTitle.Trim();
        string directorName = string.IsNullOrWhiteSpace(branding.DirectorName)
            ? "............................"
            : branding.DirectorName.Trim();

        var wrapper = new Border
        {
            FlowDirection = FlowDirection.RightToLeft,
            BorderBrush = new SolidColorBrush(Color.FromRgb(180, 190, 204)),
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
            DocumentBrandingSnapshot.DefaultSealBasePx,
            branding.SealScale,
            MaxSealSlotPx,
            MaxSealSlotPx,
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
            DocumentBrandingSnapshot.DefaultSignatureMaxWidthPx,
            branding.SignatureScale,
            MaxSignatureSlotWidthPx,
            MaxSignatureSlotHeightPx,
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
                Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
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

        FontFamily font = (FontFamily?)System.Windows.Application.Current?.TryFindResource("Pencil.FontMain")
            ?? new FontFamily(new Uri("pack://application:,,,/Pencil2.UI;component/Fonts/"), "./#IBM Plex Sans Arabic");

        var doc = new FlowDocument
        {
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = font,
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
            Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
            FontSize = 10.5,
            Margin = new Thickness(0, 0, 0, 12),
        });

        AddApprovalFooter(doc, branding, previewDate, showSealOverride: showSeal, foreground: Brushes.Black);
        return doc;
    }

    public static BitmapImage? TryDecodeFrozenBitmap(ImmutableArray<byte> bytes)
    {
        if (bytes.IsDefaultOrEmpty || bytes.Length == 0)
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
        int basePx,
        int scalePercent,
        double maxSlotWidthPx,
        double maxSlotHeightPx,
        string automationName)
    {
        BitmapImage? source = TryDecodeFrozenBitmap(bytes);
        if (source is null)
        {
            return null;
        }

        double resolvedPx = DocumentBrandingSnapshot.ResolvePixelSize(basePx, scalePercent);
        double boundedW = Math.Min(maxSlotWidthPx, resolvedPx);
        double boundedH = Math.Min(maxSlotHeightPx, resolvedPx);

        var image = new Image
        {
            Source = source,
            MaxWidth = boundedW,
            MaxHeight = boundedH,
            Stretch = Stretch.Uniform,
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        System.Windows.Automation.AutomationProperties.SetName(image, automationName);
        return image;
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
