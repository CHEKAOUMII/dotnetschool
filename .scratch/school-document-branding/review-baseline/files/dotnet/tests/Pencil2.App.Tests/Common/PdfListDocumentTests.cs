using Pencil2.App.Common.Documents;
using Pencil2.App.Students;
using Pencil2.App.Teachers;
using Xunit;

namespace Pencil2.App.Tests.Common;

public sealed class PdfListDocumentTests
{
    private static PdfDocumentMetadata Metadata => new() { Kind = "list", Title = "Title", SchoolYear = "2026", Context = "class", SuggestedFileName = "list.pdf", CapturedAt = DateTimeOffset.UnixEpoch };

    [Fact]
    public void EmptyListsAreRejected()
    {
        Assert.Throws<ArgumentException>(() => new StudentListPdfDocument(Metadata, []));
        Assert.Throws<ArgumentException>(() => new TeacherListPdfDocument(Metadata, []));
    }
}
