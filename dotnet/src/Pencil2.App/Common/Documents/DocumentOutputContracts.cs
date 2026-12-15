using Pencil2.App.Services;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using QuestPDF.Infrastructure;

namespace Pencil2.App.Common.Documents;

public enum PreviewAdmission
{
    Accepted,
    AlreadyOpen,
    Closing,
    Cancelled,
}

public static class DocumentPreviewFeedback
{
    public const string ClosingMessage = "انتظر اكتمال إغلاق المعاينة السابقة قبل فتح وثيقة أخرى.";

    public static bool NotifyIfClosing(
        PreviewAdmission admission,
        IMessageService? messages = null,
        Action<string>? setInlineStatus = null,
        IUserPrompts? prompts = null)
    {
        if (admission != PreviewAdmission.Closing)
        {
            return false;
        }

        setInlineStatus?.Invoke(ClosingMessage);
        if (messages is not null)
        {
            messages.Toast(ClosingMessage, MessageSeverity.Warning);
        }
        else
        {
            prompts?.Toast(ClosingMessage);
        }

        return true;
    }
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

    /// <summary>
    /// School session the rows were captured under (tenant pin, wave-3 batch
    /// 08). Null in preserved single-school mode; when present it must still
    /// match the active session at preview admission (T15). Falls back to the
    /// branding snapshot's own pin when unset.
    /// </summary>
    public SchoolSessionIdentity? School { get; init; }
    public bool ShowCaptureDate { get; init; } = true;
    public bool ShowPageNumbers { get; init; } = true;
    private readonly bool? _showSeal;
    public bool ShowSeal
    {
        get => _showSeal ?? (Branding?.ShowSeal ?? false);
        init => _showSeal = value;
    }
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
