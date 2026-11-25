using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Pencil2.Application.SettingsMin;

namespace Pencil2.App.Settings;

public interface ISchoolIdentityImagePicker
{
    byte[]? PickImageBytes(out string? errorMessage);
}

public sealed class WpfSchoolIdentityImagePicker : ISchoolIdentityImagePicker
{
    public byte[]? PickImageBytes(out string? errorMessage)
    {
        errorMessage = null;
        var dialog = new OpenFileDialog
        {
            Title = "اختيار صورة",
            Filter = "صور PNG و JPEG (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg|ملفات PNG (*.png)|*.png|ملفات JPEG (*.jpg;*.jpeg)|*.jpg;*.jpeg",
            CheckFileExists = true,
            Multiselect = false,
        };

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return null;
        }

        try
        {
            var info = new FileInfo(dialog.FileName);
            if (!info.Exists || info.Length == 0)
            {
                errorMessage = "الملف المحدد فارغ أو غير موجود.";
                return null;
            }

            if (info.Length > SchoolIdentityImageInspector.MaxFileBytes)
            {
                errorMessage = "حجم الصورة يتجاوز الحد الأقصى المسموح به (2 ميجابايت).";
                return null;
            }

            return File.ReadAllBytes(dialog.FileName);
        }
        catch (IOException)
        {
            errorMessage = "تعذر قراءة ملف الصورة المحدد.";
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            errorMessage = "ليست لديك صلاحية قراءة الملف المحدد.";
            return null;
        }
    }
}

public sealed class WpfSchoolIdentityImageNormalizer : ISchoolIdentityImageNormalizer
{
    public SchoolIdentityImageResult ValidateAndNormalizeToPng(ReadOnlySpan<byte> rawBytes)
    {
        SchoolIdentityImageInspection inspection = SchoolIdentityImageInspector.Inspect(rawBytes);
        if (!inspection.IsValid)
        {
            return new(false, string.Empty, [], 0, 0, inspection.ErrorMessage);
        }

        try
        {
            using var input = new MemoryStream(rawBytes.ToArray(), writable: false);
            BitmapDecoder decoder = BitmapDecoder.Create(
                input,
                BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);

            if (decoder.Frames.Count == 0)
            {
                return new(false, string.Empty, [], 0, 0, "ملف الصورة لا يحتوي على إطار صورة صالح.");
            }

            BitmapFrame frame = decoder.Frames[0];
            int width = frame.PixelWidth;
            int height = frame.PixelHeight;
            if (width <= 0 || height <= 0 || width > SchoolIdentityImageInspector.MaxDimensionPx || height > SchoolIdentityImageInspector.MaxDimensionPx)
            {
                return new(false, string.Empty, [], width, height, "أبعاد الصورة تتجاوز الحد الأقصى المسموح به (4096 × 4096 بكسل).");
            }

            BitmapSource source = frame.Format == PixelFormats.Bgra32
                ? frame
                : new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);

            byte[] pngBytes = EncodePng(source);
            // JPEG compression can hide several megabytes of pixels; keep the stored PNG readable by the same limits.
            while (pngBytes.Length > SchoolIdentityImageInspector.MaxFileBytes)
            {
                double scale = Math.Min(0.8, Math.Sqrt(SchoolIdentityImageInspector.MaxFileBytes / (double)pngBytes.Length) * 0.9);
                source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
                pngBytes = EncodePng(source);
            }

            return new(true, Convert.ToBase64String(pngBytes), pngBytes, source.PixelWidth, source.PixelHeight, null);
        }
        catch (Exception error) when (error is IOException or FileFormatException or NotSupportedException or ArgumentException
            or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return new(false, string.Empty, [], 0, 0, "ملف الصورة تالف أو تعذر فك ترميزه.");
        }
    }

    private static byte[] EncodePng(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }
}
