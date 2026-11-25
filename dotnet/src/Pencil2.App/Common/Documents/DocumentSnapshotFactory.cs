using Pencil2.Application.SettingsMin;

namespace Pencil2.App.Common.Documents;

public enum DocumentOutputTarget
{
    Print,
    Pdf,
}

public interface IDocumentOutputSnapshot
{
    string DocumentSchoolYear { get; }
    bool ShowSeal { get; }
    int RowCount { get; }
    PdfInputSize InputSize { get; }
    DocumentBrandingSnapshot? Branding { get; }
}

public sealed record DocumentSnapshotPreparation<TSnapshot> where TSnapshot : class
{
    public Func<CancellationToken, Task>? ResolveSelectionAsync { get; init; }
    public required Func<TSnapshot> CaptureSelection { get; init; }
    public ISchoolIdentityStore? IdentityStore { get; init; }
    public required Func<TSnapshot, DocumentBrandingSnapshot?, TSnapshot> AttachBranding { get; init; }
    public bool AllowEmpty { get; init; }
    public Action? OnEmpty { get; init; }
}

public static class DocumentSnapshotFactory
{
    public static async Task<TSnapshot?> PrepareAsync<TSnapshot>(
        DocumentOutputTarget target,
        DocumentSnapshotPreparation<TSnapshot> preparation,
        CancellationToken ct = default)
        where TSnapshot : class, IDocumentOutputSnapshot
    {
        ArgumentNullException.ThrowIfNull(preparation.CaptureSelection);
        ArgumentNullException.ThrowIfNull(preparation.AttachBranding);
        ct.ThrowIfCancellationRequested();

        if (preparation.ResolveSelectionAsync is not null)
        {
            await preparation.ResolveSelectionAsync(ct).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();
        }

        TSnapshot snapshot = preparation.CaptureSelection();
        if (snapshot.RowCount == 0 && !preparation.AllowEmpty)
        {
            preparation.OnEmpty?.Invoke();
            return null;
        }

        if (target == DocumentOutputTarget.Pdf)
        {
            DocumentOutputService.CheckInputSize(snapshot.InputSize);
        }

        if (preparation.IdentityStore is null)
        {
            return snapshot;
        }

        SchoolIdentity identity = await preparation.IdentityStore.GetAsync(ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();

        DocumentBrandingSnapshot branding = DocumentBrandingSnapshot.FromIdentity(
            identity,
            documentSchoolYear: snapshot.DocumentSchoolYear,
            showSeal: snapshot.ShowSeal);
        return preparation.AttachBranding(snapshot, branding);
    }
}
