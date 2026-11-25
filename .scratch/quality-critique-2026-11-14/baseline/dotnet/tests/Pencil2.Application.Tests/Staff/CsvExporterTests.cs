using System.Text;
using Pencil2.Application.Staff;
using Xunit;

namespace Pencil2.Application.Tests.Staff;

public sealed class CsvExporterTests
{
    [Theory]
    [InlineData("plain", "\"plain\"")]
    [InlineData("a\"b", "\"a\"\"b\"")]
    [InlineData("=1+1", "\"'=1+1\"")]
    [InlineData("+32", "\"'+32\"")]
    [InlineData("-5", "\"'-5\"")]
    [InlineData("@user", "\"'@user\"")]
    [InlineData(null, "\"\"")]
    public void EscapeCellQuotesAndHardensFormulas(object? value, string expected)
    {
        Assert.Equal(expected, CsvExporter.EscapeCell(value));
    }

    [Fact]
    public void EscapeCellHardensTabAndCarriageReturnLeads()
    {
        Assert.Equal("\"'\ta\"", CsvExporter.EscapeCell("\ta"));
        Assert.Equal("\"'\ra\"", CsvExporter.EscapeCell("\ra"));
        Assert.Equal("\"a\tb\"", CsvExporter.EscapeCell("a\tb"));
    }

    [Fact]
    public void BuildFileEmitsBomHeaderAndLfRows()
    {
        string csv = CsvExporter.BuildFile(
            ["الأستاذ", "المعدل"],
            new[] { new object?[] { "أحمد", 14 }, new object?[] { "=hack", null } });

        string[] lines = csv.Split('\n');
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("\uFEFFالأستاذ,المعدل", lines[0]);
        Assert.Equal("\"أحمد\",\"14\"", lines[1]);
        Assert.Equal("\"'=hack\",\"\"", lines[2]);
    }

    [Fact]
    public void ToBytesEncodesBomAsUtf8()
    {
        byte[] bytes = CsvExporter.ToBytes(CsvExporter.BuildFile(["h"], []));

        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3));
        Assert.Equal("﻿h", Encoding.UTF8.GetString(bytes));
    }
}
