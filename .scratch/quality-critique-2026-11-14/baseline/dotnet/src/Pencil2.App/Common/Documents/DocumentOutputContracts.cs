using Pencil2.Application.SettingsMin;
using QuestPDF.Infrastructure;

namespace Pencil2.App.Common.Documents;

public enum PreviewAdmission
{
    Accepted,
    AlreadyOpen,
    Closing,
    Cancelled,
}

public sealed record PdfDocumentMetadata
{
    public required string Kind { get; init; }
    public required string Title { get; init; }
    public required string SchoolYear { get; init; }
    public required string Context { get; init; }
    public required DateTimeOffset CapturedAt { get; init; }
    public required string SuggestedFileName { get; init; }
    public string Cycle { get; init; } = string.Empty;
    public bool IsDraft { get; init; }
    public int? RowCount { get; init; }
    public DocumentBrandingSnapshot? Branding { get; init; }
    public bool ShowSeal { get; init; }
}

public interface ISealToggleablePdfDocument : IDocument
{
    PdfDocumentMetadata Metadata { get; }
    bool CanToggleSeal { get; }
    ISealToggleablePdfDocument WithSeal(bool showSeal);
}

public readonly record struct PdfInputSize(int Items, int TextCharacters);

// The document must contain copied values only. Admission transfers its ownership;
// it may not retain a source page, page cancellation token, or live query callback.
public sealed record PdfPreviewRequest(
    PdfDocumentMetadata Metadata,
    IDocument Document,
    PdfInputSize InputSize);

public interface IDocumentOutputService
{
    Task<PreviewAdmission> TryOpenPreviewAsync(PdfPreviewRequest request, CancellationToken cancellationToken = default);
    Task CloseAsync();
}
