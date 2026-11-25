using QuestPDF.Drawing;
using QuestPDF.Infrastructure;

namespace Pencil2.App.Common.Documents;

internal static class PdfFontRegistry
{
    private static readonly object Gate = new();
    private static bool _registered;

    internal static void EnsureRegistered()
    {
        lock (Gate)
        {
            if (_registered)
            {
                return;
            }
            // The distributing owner self-certified Community eligibility; the
            // record is in shared-document-output/license_basis.md.
            QuestPDF.Settings.License = LicenseType.Community;
            QuestPDF.Settings.UseSystemFonts = false;
            string temporaryRoot = Path.Combine(BrowserProfileLease.LocalRoot, "engine");
            Directory.CreateDirectory(temporaryRoot);
            QuestPDF.Settings.TemporaryStoragePath = temporaryRoot;
            foreach (string name in new[] { "IBMPlexSansArabic-Regular", "IBMPlexSansArabic-SemiBold", "IBMPlexSansArabic-Bold", "NotoKufiArabic-SemiBold", "NotoKufiArabic-Bold" })
            {
                var uri = new Uri($"pack://application:,,,/Pencil2.UI;component/Fonts/{name}.ttf");
                using Stream font = System.Windows.Application.GetResourceStream(uri)?.Stream
                    ?? throw new InvalidOperationException("Bundled PDF font is unavailable.");
                FontManager.RegisterFontFromStream(font);
            }
            _registered = true;
        }
    }
}
