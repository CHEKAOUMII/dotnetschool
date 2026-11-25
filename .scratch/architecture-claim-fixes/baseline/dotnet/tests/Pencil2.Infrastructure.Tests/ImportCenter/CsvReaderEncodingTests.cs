using System.IO;
using System.Text;
using Pencil2.Application.ImportCenter;
using Pencil2.Infrastructure.ImportCenter.Readers;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

public sealed class CsvReaderEncodingTests
{
    static CsvReaderEncodingTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    [Fact]
    public async Task Windows1256ArabicCsvImportsCleanly()
    {
        Encoding win1256 = Encoding.GetEncoding(1256);
        string csvContent = "code,fullName,level\r\nM123456,محمد علي,1AC\r\n";
        byte[] bytes = win1256.GetBytes(csvContent);

        string tempPath = Path.Combine(Path.GetTempPath(), "test_1256_" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            await File.WriteAllBytesAsync(tempPath, bytes);

            CsvReader reader = new();
            IReadOnlyList<ImportRow> rows = await reader.ReadAsync(tempPath, ImportKind.MassarStudents);

            ImportRow row = Assert.Single(rows);
            Assert.Equal("M123456", row.Values["code"]);
            Assert.Equal("محمد علي", row.Values["full_name"]);
            Assert.DoesNotContain('\uFFFD', row.Values["full_name"]!);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    [Fact]
    public async Task CorruptedOrBinaryFileIsRejectedWithCsvInvalidEncoding()
    {
        // Binary bytes containing NUL and unmappable bytes
        byte[] corruptedBytes = [0xFF, 0xFE, 0x00, 0x81, 0x8D, 0x00, 0x90, 0x9D];
        string tempPath = Path.Combine(Path.GetTempPath(), "test_corrupt_" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            await File.WriteAllBytesAsync(tempPath, corruptedBytes);

            CsvReader reader = new();
            ImportValidationException ex = await Assert.ThrowsAsync<ImportValidationException>(
                () => reader.ReadAsync(tempPath, ImportKind.MassarStudents));

            Assert.Equal(ImportErrorCodes.CsvInvalidEncoding, ex.Code);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    [Fact]
    public async Task CleanUtf8CsvImportsAsBefore()
    {
        string csvContent = "code,fullName,level\r\nM654321,فاطمة الزهراء,2AC\r\n";
        byte[] bytes = Encoding.UTF8.GetBytes(csvContent);

        string tempPath = Path.Combine(Path.GetTempPath(), "test_utf8_" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            await File.WriteAllBytesAsync(tempPath, bytes);

            CsvReader reader = new();
            IReadOnlyList<ImportRow> rows = await reader.ReadAsync(tempPath, ImportKind.MassarStudents);

            ImportRow row = Assert.Single(rows);
            Assert.Equal("M654321", row.Values["code"]);
            Assert.Equal("فاطمة الزهراء", row.Values["full_name"]);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }
}
