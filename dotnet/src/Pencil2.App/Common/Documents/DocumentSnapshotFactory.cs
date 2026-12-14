using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Domain.Common;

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

    /// <summary>
    /// Active session school identity source (wave-3 batch 08). When supplied,
    /// the pin is read before the selection resolves, stamped onto the fetched
    /// branding, and re-read afterwards; a changed/missing pin aborts the
    /// preparation so rows captured under one school never meet another
    /// school's letterhead (T15). Null in preserved single-school mode.
    /// </summary>
    public Func<SchoolSessionIdentity?>? CurrentSchool { get; init; }

    /// <summary>Visible non-production mark stamped with the tenant pin (T28); null keeps any mark already present.</summary>
    public string? TenantMark { get; init; }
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

        // Pin the capturing session before any awaited selection work, so a
        // school switch during preparation is detected instead of silently
        // adopting the new school's identity for the old school's rows (T15).
        if (preparation.CurrentSchool is null && preparation.IdentityStore is Services.Pilot.PilotSchoolIdentityStore pilot)
        {
            preparation = preparation with { CurrentSchool = () => pilot.CurrentSchool };
        }
        SchoolSessionIdentity? capturedSchool = preparation.CurrentSchool?.Invoke();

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
            RequireSameSchool(preparation, capturedSchool);
            return snapshot;
        }

        SchoolIdentity identity = await preparation.IdentityStore.GetAsync(ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();

        DocumentBrandingSnapshot branding = DocumentBrandingSnapshot.FromIdentity(
            identity,
            documentSchoolYear: snapshot.DocumentSchoolYear,
            showSeal: snapshot.ShowSeal);
        if (capturedSchool is { } school)
        {
            if (branding.HasTenantPin)
            {
                DocumentTenantGuard.RequireCurrent(capturedSchool, branding, school);
            }
            branding = branding.WithTenantPin(
                school.TenantId,
                school.LoginCode,
                school.AccessGeneration,
                preparation.TenantMark);
        }
        else if (!string.IsNullOrWhiteSpace(preparation.TenantMark))
        {
            branding = branding with { TenantMark = preparation.TenantMark.Trim() };
        }

        TSnapshot branded = preparation.AttachBranding(snapshot, branding);
        RequireSameSchool(preparation, capturedSchool);
        DocumentTenantGuard.RequireCurrent(capturedSchool, branded.Branding, preparation.CurrentSchool?.Invoke());
        return branded;
    }

    private static void RequireSameSchool<TSnapshot>(
        DocumentSnapshotPreparation<TSnapshot> preparation,
        SchoolSessionIdentity? capturedSchool)
        where TSnapshot : class
    {
        if (preparation.CurrentSchool is null)
        {
            return;
        }

        if (!DocumentTenantGuard.SameSchool(capturedSchool, preparation.CurrentSchool()))
        {
            throw new BusinessRuleException(DocumentTenantGuard.TenantChangedMessage, DocumentTenantGuard.TenantChangedCode);
        }
    }
}
