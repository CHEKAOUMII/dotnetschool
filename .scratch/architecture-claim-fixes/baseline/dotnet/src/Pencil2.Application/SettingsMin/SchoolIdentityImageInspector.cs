using System.Buffers.Binary;

namespace Pencil2.Application.SettingsMin;

public sealed record SchoolIdentityImageInspection(
    bool IsValid,
    string Format,
    int Width,
    int Height,
    string? ErrorMessage);

/// <summary>
/// Pure header/bounds validator and safe base64 codec for PNG/JPEG branding assets.
/// Checks file size and PNG IHDR / JPEG SOF dimensions before full pixel decoding.
/// </summary>
public static class SchoolIdentityImageInspector
{
    public const int MaxFileBytes = 2 * 1024 * 1024;
    public const int MaxDimensionPx = 4096;

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static SchoolIdentityImageInspection Inspect(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return new(false, string.Empty, 0, 0, "الملف المحدد فارغ أو غير صالح.");
        }

        if (bytes.Length > MaxFileBytes)
        {
            return new(false, string.Empty, 0, 0, "حجم الصورة يتجاوز الحد الأقصى المسموح به (2 ميجابايت).");
        }

        if (TryInspectPng(bytes, out int pngWidth, out int pngHeight, out string? pngError))
        {
            return ValidateDimensions("PNG", pngWidth, pngHeight);
        }

        if (pngError is not null)
        {
            return new(false, "PNG", 0, 0, pngError);
        }

        if (TryInspectJpeg(bytes, out int jpegWidth, out int jpegHeight, out string? jpegError))
        {
            return ValidateDimensions("JPEG", jpegWidth, jpegHeight);
        }

        if (jpegError is not null)
        {
            return new(false, "JPEG", 0, 0, jpegError);
        }

        return new(false, string.Empty, 0, 0, "صيغة الصورة غير مدعومة. يرجى اختيار ملف PNG أو JPEG صالح.");
    }

    public static bool TryDecodeBase64(string? raw, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string normalized = StripOptionalDataUriPrefix(raw).Trim();
        if (normalized.Length == 0)
        {
            return false;
        }

        if (normalized.Any(char.IsWhiteSpace))
        {
            normalized = string.Concat(normalized.Where(c => !char.IsWhiteSpace(c)));
        }

        int maxDecoded = ((normalized.Length + 3) / 4) * 3;
        if (maxDecoded > MaxFileBytes + 32)
        {
            return false;
        }

        byte[] buffer = new byte[maxDecoded];
        if (!Convert.TryFromBase64String(normalized, buffer, out int written) || written <= 0)
        {
            return false;
        }

        byte[] exact = buffer.AsSpan(0, written).ToArray();
        SchoolIdentityImageInspection inspection = Inspect(exact);
        if (!inspection.IsValid)
        {
            return false;
        }

        bytes = exact;
        return true;
    }

    public static string StripOptionalDataUriPrefix(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        const string base64Marker = ";base64,";
        if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            int idx = value.IndexOf(base64Marker, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                return value[(idx + base64Marker.Length)..];
            }
        }

        return value;
    }

    private static SchoolIdentityImageInspection ValidateDimensions(string format, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return new(false, format, width, height, "أبعاد الصورة غير صالحة أو تالفة.");
        }

        if (width > MaxDimensionPx || height > MaxDimensionPx)
        {
            return new(false, format, width, height, "أبعاد الصورة تتجاوز الحد الأقصى المسموح به (4096 × 4096 بكسل).");
        }

        return new(true, format, width, height, null);
    }

    private static bool TryInspectPng(ReadOnlySpan<byte> bytes, out int width, out int height, out string? error)
    {
        width = 0;
        height = 0;
        error = null;

        if (bytes.Length < PngSignature.Length || !bytes[..PngSignature.Length].SequenceEqual(PngSignature))
        {
            return false;
        }

        if (bytes.Length < 24 || bytes[12] != (byte)'I' || bytes[13] != (byte)'H' || bytes[14] != (byte)'D' || bytes[15] != (byte)'R')
        {
            error = "ملف PNG تالف أو غير مكتمل.";
            return false;
        }

        width = BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(16, 4));
        height = BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(20, 4));
        return true;
    }

    private static bool TryInspectJpeg(ReadOnlySpan<byte> bytes, out int width, out int height, out string? error)
    {
        width = 0;
        height = 0;
        error = null;

        if (bytes.Length < 2 || bytes[0] != 0xFF || bytes[1] != 0xD8)
        {
            return false;
        }

        int offset = 2;
        while (offset < bytes.Length - 1)
        {
            if (bytes[offset] != 0xFF)
            {
                error = "ملف JPEG تالف أو غير صالح.";
                return false;
            }

            while (offset < bytes.Length && bytes[offset] == 0xFF)
            {
                offset++;
            }

            if (offset >= bytes.Length)
            {
                break;
            }

            byte marker = bytes[offset++];

            // Standalone markers without payload
            if (marker == 0x00 || marker == 0x01 || marker is >= 0xD0 and <= 0xD7 || marker == 0xD8)
            {
                continue;
            }

            // EOI / SOS before frame header
            if (marker == 0xD9 || marker == 0xDA)
            {
                break;
            }

            if (offset + 2 > bytes.Length)
            {
                error = "ملف JPEG تالف أو غير مكتمل.";
                return false;
            }

            int segmentLength = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset, 2));
            if (segmentLength < 2 || offset + segmentLength > bytes.Length)
            {
                error = "ملف JPEG تالف أو غير مكتمل.";
                return false;
            }

            if (IsStartOfFrameMarker(marker))
            {
                if (segmentLength < 7)
                {
                    error = "ملف JPEG تالف أو غير مكتمل.";
                    return false;
                }

                height = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset + 3, 2));
                width = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset + 5, 2));
                return true;
            }

            offset += segmentLength;
        }

        error = "تعذر قراءة أبعاد صورة JPEG.";
        return false;
    }

    private static bool IsStartOfFrameMarker(byte marker) =>
        marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF;
}
