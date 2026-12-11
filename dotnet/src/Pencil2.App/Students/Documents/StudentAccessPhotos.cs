using System.IO;
using System.Windows.Media.Imaging;

namespace Pencil2.App.Students.Documents;

internal static class StudentAccessPhotos
{
    internal static Dictionary<string, byte[]> Read(string folder, HashSet<string> codes, CancellationToken ct)
    {
        var photos = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in Directory.EnumerateFiles(folder))
        {
            ct.ThrowIfCancellationRequested();
            string code = Path.GetFileNameWithoutExtension(path);
            if (!codes.Contains(code) || photos.ContainsKey(code)
                || Path.GetExtension(path).ToLowerInvariant() is not (".jpg" or ".jpeg" or ".png"))
            {
                continue;
            }

            try
            {
                using var source = File.OpenRead(path);
                if (source.Length is 0 or > 5_000_000)
                {
                    continue;
                }
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = source;
                image.DecodePixelWidth = 180;
                image.EndInit();

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using var output = new MemoryStream();
                encoder.Save(output);
                photos.Add(code, output.ToArray());
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or NotSupportedException or FileFormatException)
            {
                // A damaged or inaccessible photo does not block the other cards.
            }
        }
        return photos;
    }
}
