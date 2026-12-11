using System.Buffers.Binary;
using Pencil2.Application.SettingsMin;

namespace Pencil2.Server.Settings;

internal sealed class ServerSchoolIdentityImageNormalizer : ISchoolIdentityImageNormalizer
{
    public SchoolIdentityImageResult ValidateAndNormalizeToPng(ReadOnlySpan<byte> rawBytes)
    {
        SchoolIdentityImageInspection inspection = SchoolIdentityImageInspector.Inspect(rawBytes);
        if (!inspection.IsValid || inspection.Format != "PNG" || !HasCompletePng(rawBytes))
        {
            return new(false, string.Empty, [], 0, 0,
                inspection.ErrorMessage ?? "اختر صورة PNG صالحة من تطبيق Windows قبل الحفظ.");
        }

        return new(true, Convert.ToBase64String(rawBytes), rawBytes.ToArray(), inspection.Width, inspection.Height, null);
    }

    private static bool HasCompletePng(ReadOnlySpan<byte> png)
    {
        ReadOnlySpan<byte> chunks = png[8..];
        bool hasData = false;
        while (chunks.Length >= 12)
        {
            uint size = BinaryPrimitives.ReadUInt32BigEndian(chunks);
            if (size > chunks.Length - 12)
            {
                return false;
            }

            ReadOnlySpan<byte> tag = chunks.Slice(4, 4);
            int chunkLength = (int)size + 12;
            if (tag.SequenceEqual("IEND"u8))
            {
                return hasData && size == 0 && chunks.Length == chunkLength;
            }

            hasData |= tag.SequenceEqual("IDAT"u8) && size > 0;
            chunks = chunks[chunkLength..];
        }

        return false;
    }
}
