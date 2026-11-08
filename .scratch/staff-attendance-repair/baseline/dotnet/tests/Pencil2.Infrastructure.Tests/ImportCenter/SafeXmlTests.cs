using System.Text;
using System.Xml.Linq;
using Pencil2.Application.ImportCenter;
using Pencil2.Infrastructure.ImportCenter.Readers;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

public sealed class SafeXmlTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoadsUtf8WithOrWithoutBomAndMatchesNamespacedLocalNames(bool bom)
    {
        string path = WriteXml("<root xmlns='urn:fixture'><child>value</child></root>", bom);
        try
        {
            XDocument document = await SafeXml.LoadAsync(path, "ROOT");

            Assert.True(SafeXml.HasLocalName(document.Root, "root"));
            Assert.Equal("value", document.Root!.Elements().Single().Value);
            Assert.True(SafeXml.HasLocalName(document.Root.Elements().Single(), "CHILD"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task IgnoresCommentsAndProcessingInstructions()
    {
        string path = WriteXml("<?marker ignored?><root><!-- ignored --><child /></root>");
        try
        {
            XDocument document = await SafeXml.LoadAsync(path);

            Assert.DoesNotContain(document.DescendantNodes(), node =>
                node is XComment or XProcessingInstruction);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("<root><child></root>")]
    [InlineData("<!DOCTYPE root [<!ENTITY local 'blocked'>]><root>&local;</root>")]
    public async Task InvalidOrDtdXmlBecomesInvalidData(string xml)
    {
        string path = WriteXml(xml);
        try
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => SafeXml.LoadAsync(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task WrongRootBecomesUnknownTemplate()
    {
        string path = WriteXml("<other />");
        try
        {
            ImportTemplateException exception = await Assert.ThrowsAsync<ImportTemplateException>(
                () => SafeXml.LoadAsync(path, "DsAgentExport"));
            Assert.Contains("DsAgentExport", exception.Message);
            Assert.Contains("other", exception.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task RejectsFilesOverTheSizeLimitBeforeParsing()
    {
        string path = Path.Combine(AppContext.BaseDirectory, $"safe-xml-{Guid.NewGuid():N}.xml");
        try
        {
            await using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            {
                stream.SetLength(SafeXml.MaximumFileSizeBytes + 1);
            }

            await Assert.ThrowsAsync<InvalidDataException>(() => SafeXml.LoadAsync(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task HonorsPreCanceledToken()
    {
        string path = WriteXml("<root />");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => SafeXml.LoadAsync(path, cancellation.Token));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string WriteXml(string xml, bool bom = false)
    {
        string path = Path.Combine(AppContext.BaseDirectory, $"safe-xml-{Guid.NewGuid():N}.xml");
        byte[] content = Encoding.UTF8.GetBytes(xml);
        File.WriteAllBytes(
            path,
            bom ? Encoding.UTF8.GetPreamble().Concat(content).ToArray() : content);
        return path;
    }
}
