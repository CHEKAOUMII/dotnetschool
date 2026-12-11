using System.Globalization;
using System.Windows;
using Pencil2.Application.SettingsMin;

namespace Pencil2.App.Common.Documents;

internal static class DocumentBrandingFormatter
{
    internal static string FormatIssueDateLine(DocumentBrandingSnapshot branding, DateTimeOffset issueDate)
    {
        string formattedDate = issueDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        return string.IsNullOrWhiteSpace(branding.City)
            ? $"في {formattedDate}"
            : $"حُرر بـ: {branding.City.Trim()}، في {formattedDate}";
    }

    internal static string FormatDirectorTitle(DocumentBrandingSnapshot branding) =>
        string.IsNullOrWhiteSpace(branding.DirectorTitle)
            ? "مدير(ة) المؤسسة"
            : branding.DirectorTitle.Trim();

    internal static string FormatDirectorName(DocumentBrandingSnapshot branding) =>
        string.IsNullOrWhiteSpace(branding.DirectorName)
            ? "............................"
            : branding.DirectorName.Trim();

    internal static Size ResolveSignatureSizePx(
        DocumentBrandingSnapshot branding,
        double maxWidthPx,
        double maxHeightPx)
    {
        double width = Math.Min(
            maxWidthPx,
            DocumentBrandingSnapshot.ResolvePixelSize(
                DocumentBrandingSnapshot.DefaultSignatureMaxWidthPx, branding.SignatureScale));
        double height = Math.Min(
            maxHeightPx,
            DocumentBrandingSnapshot.ResolvePixelSize(
                DocumentBrandingSnapshot.DefaultSignatureMaxHeightPx, branding.SignatureScale));
        return new Size(width, height);
    }
}
