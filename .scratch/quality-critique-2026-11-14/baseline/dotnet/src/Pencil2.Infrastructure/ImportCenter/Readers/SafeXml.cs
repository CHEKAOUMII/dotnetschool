using System.Xml;
using System.Xml.Linq;
using Pencil2.Application.ImportCenter;

namespace Pencil2.Infrastructure.ImportCenter.Readers;

/// <summary>Bounded, DTD-prohibiting XML loading for import readers.</summary>
public static class SafeXml
{
    public const long MaximumFileSizeBytes = 20L * 1024 * 1024;
    public const long MaximumCharactersInDocument = 40_000_000;

    public static Task<XDocument> LoadAsync(string path, CancellationToken cancellationToken = default) =>
        LoadCoreAsync(path, expectedRootLocalName: null, cancellationToken);

    /// <summary>Loads an XML document and rejects an unexpected root as an unknown template.</summary>
    public static Task<XDocument> LoadAsync(
        string path,
        string expectedRootLocalName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedRootLocalName);
        return LoadCoreAsync(path, expectedRootLocalName, cancellationToken);
    }

    /// <summary>Matches XML elements by local name, ignoring namespace and case.</summary>
    public static bool HasLocalName(XElement? element, string localName) =>
        element is not null
        && string.Equals(element.Name.LocalName, localName, StringComparison.OrdinalIgnoreCase);

    private static Task<XDocument> LoadCoreAsync(
        string path,
        string? expectedRootLocalName,
        CancellationToken cancellationToken) =>
        Task.Run(
            () => LoadDocumentAsync(path, expectedRootLocalName, cancellationToken),
            cancellationToken);

    private static async Task<XDocument> LoadDocumentAsync(
        string path,
        string? expectedRootLocalName,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        EnsureFileSize(path);

        await using FileStream stream = OpenXmlFile(path);

        XDocument document;
        try
        {
            using XmlReader reader = XmlReader.Create(stream, CreateReaderSettings());
            document = await XDocument.LoadAsync(reader, LoadOptions.None, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (XmlException exception)
        {
            throw new InvalidDataException("The XML file is malformed or contains prohibited content.", exception);
        }

        cancellationToken.ThrowIfCancellationRequested();
        EnsureExpectedRoot(document, expectedRootLocalName);
        return document;
    }

    private static void EnsureFileSize(string path)
    {
        if (new FileInfo(path).Length > MaximumFileSizeBytes)
        {
            throw TooLarge();
        }
    }

    private static FileStream OpenXmlFile(string path)
    {
        var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length <= MaximumFileSizeBytes)
        {
            return stream;
        }

        stream.Dispose();
        throw TooLarge();
    }

    private static XmlReaderSettings CreateReaderSettings() =>
        new()
        {
            Async = true,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument = MaximumCharactersInDocument,
        };

    private static void EnsureExpectedRoot(XDocument document, string? expectedRootLocalName)
    {
        if (expectedRootLocalName is null || HasLocalName(document.Root, expectedRootLocalName))
        {
            return;
        }

        string actualRoot = document.Root?.Name.LocalName ?? "(none)";
        throw new ImportTemplateException(
            $"Expected XML root '{expectedRootLocalName}', found '{actualRoot}'.");
    }

    private static InvalidDataException TooLarge() =>
        new($"XML imports must not exceed {MaximumFileSizeBytes / (1024 * 1024)} MB.");
}
