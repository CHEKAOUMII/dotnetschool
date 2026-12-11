using System.Collections.Immutable;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pencil2.Application.SettingsMin;

namespace Pencil2.App.Common.Documents;

internal sealed record MinistryLogoImage(BitmapSource Source, Size Size, ImmutableArray<byte> OriginalBytes)
{
    private const string HorizontalArabicResourceName = "Pencil2.App.Assets.MinistryLogoHorizontalAr.png";

    private static readonly Lazy<(BitmapSource? Source, byte[]? PdfBytes)> HorizontalArabicAsset = new(
        LoadHorizontalArabicAsset,
        LazyThreadSafetyMode.ExecutionAndPublication);

    public static (BitmapSource? Source, byte[]? PdfBytes) GetHorizontalArabicLogo() =>
        HorizontalArabicAsset.Value;

    public static MinistryLogoImage? Read(DocumentBrandingSnapshot branding, int? maxHeightPx)
    {
        if (FlowDocumentBrandingBuilder.TryDecodeFrozenBitmap(branding.MinistryLogoBytes) is not { } bitmap)
        {
            return null;
        }

        int slotSize = DocumentBrandingSnapshot.ResolveMinistryLogoPixelSize(branding.MinistryLogoScale);
        Size size = FlowDocumentBrandingBuilder.FitImage(bitmap, slotSize, Math.Min(slotSize, maxHeightPx ?? slotSize));
        BitmapSource artwork = TrimBlankRows(bitmap);

        // Keep the configured scale while removing the space reserved for blank rows.
        size.Height *= (double)artwork.PixelHeight / bitmap.PixelHeight;
        return new MinistryLogoImage(artwork, size, branding.MinistryLogoBytes);
    }

    public byte[] GetPdfBytes()
    {
        if (Source is not CroppedBitmap)
        {
            return OriginalBytes.ToArray();
        }

        return EncodePng(Source);
    }

    private static (BitmapSource? Source, byte[]? PdfBytes) LoadHorizontalArabicAsset()
    {
        using Stream? stream = typeof(MinistryLogoImage).Assembly
            .GetManifestResourceStream(HorizontalArabicResourceName);
        if (stream is null)
        {
            return (null, null);
        }

        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.StreamSource = stream;
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.EndInit();
        bitmap.Freeze();

        BitmapSource trimmed = TrimBlankEdges(bitmap);
        return (trimmed, EncodePng(trimmed));
    }

    private static byte[] EncodePng(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static BitmapSource TrimBlankRows(BitmapSource source) =>
        TrimBlankBounds(source, trimHorizontal: false);

    private static BitmapSource TrimBlankEdges(BitmapSource source) =>
        TrimBlankBounds(source, trimHorizontal: true);

    private static BitmapSource TrimBlankBounds(BitmapSource source, bool trimHorizontal)
    {
        BitmapSource pixels = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        if (pixels.CanFreeze && !pixels.IsFrozen)
        {
            pixels.Freeze();
        }

        int width = pixels.PixelWidth;
        int height = pixels.PixelHeight;
        int stride = width * 4;
        byte[] buffer = new byte[stride * height];
        pixels.CopyPixels(buffer, stride, 0);

        int top = 0;
        int bottom = height;
        while (top < bottom && IsBlankRow(top))
        {
            top++;
        }

        if (top == bottom)
        {
            return source;
        }

        while (bottom > top + 1 && IsBlankRow(bottom - 1))
        {
            bottom--;
        }

        int left = 0;
        int right = width;
        if (trimHorizontal)
        {
            while (left < right && IsBlankColumn(left))
            {
                left++;
            }

            while (right > left + 1 && IsBlankColumn(right - 1))
            {
                right--;
            }
        }

        if (top == 0 && bottom == height && left == 0 && right == width)
        {
            return source;
        }

        var cropped = new CroppedBitmap(source, new Int32Rect(left, top, right - left, bottom - top));
        cropped.Freeze();
        return cropped;

        bool IsBlankRow(int y)
        {
            int rowStart = y * stride;
            for (int x = 0; x < width; x++)
            {
                if (!IsBlankPixel(rowStart + x * 4))
                {
                    return false;
                }
            }
            return true;
        }

        bool IsBlankColumn(int x)
        {
            for (int y = top; y < bottom; y++)
            {
                if (!IsBlankPixel(y * stride + x * 4))
                {
                    return false;
                }
            }
            return true;
        }

        bool IsBlankPixel(int offset)
        {
            const int whiteTolerance = 5;
            int darkest = Math.Min(buffer[offset], Math.Min(buffer[offset + 1], buffer[offset + 2]));
            return buffer[offset + 3] * (255 - darkest) <= 255 * whiteTolerance;
        }
    }
}
