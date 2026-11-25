using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using Pencil2.App.Common.Documents;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable.Output;

public enum TimetableChangeReportFormat { Csv, Json }

public interface ITimetableOutputService
{
    Task<bool> PrintAsync(TimetablePdfSnapshot snapshot, CancellationToken ct = default);

    Task<bool> PrintAsync(TimetablePrintRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        return PrintAsync(
            TimetablePdfSnapshot.Capture(
                request,
                request.CapturedAt ?? TimeProvider.System.GetLocalNow()),
            ct);
    }

    Task<bool> PrintPreparedAsync(
        Func<TimetablePdfSnapshot> captureSelection,
        ISchoolIdentityStore? identityStore = null,
        CancellationToken ct = default);

    Task<PreviewAdmission> PreviewPdfAsync(
        Func<TimetablePdfSnapshot> captureSelection,
        IDocumentOutputService documents,
        ISchoolIdentityStore? identityStore = null,
        CancellationToken ct = default);

    Task<bool> ExportTeachersXmlAsync(ITimetableWorkspace workspace, CancellationToken ct = default);
    Task<bool> ExportChangesAsync(ITimetableWorkspace workspace, TimetableChangeReportFormat format, CancellationToken ct = default);
}

public interface ITimetableSaveFilePicker
{
    string? ChooseFile(string fileName, string filter);
}

public sealed class TimetableSaveFilePicker : ITimetableSaveFilePicker
{
    public string? ChooseFile(string fileName, string filter)
    {
        var dialog = new SaveFileDialog { FileName = fileName, Filter = filter, AddExtension = true, OverwritePrompt = true };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}

public sealed class TimetableOutputService : ITimetableOutputService
{
    private readonly ITimetablePrintService _printer;
    private readonly IActorProvider _actor;
    private readonly ITimetableSaveFilePicker _picker;
    private readonly ISchoolIdentityStore? _identityStore;

    public TimetableOutputService(
        ITimetablePrintService printer,
        IActorProvider actor,
        ITimetableSaveFilePicker picker,
        ISchoolIdentityStore? identityStore = null)
    {
        ArgumentNullException.ThrowIfNull(printer);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(picker);

        _printer = printer;
        _actor = actor;
        _picker = picker;
        _identityStore = identityStore;
    }

    public Task<bool> PrintAsync(TimetablePdfSnapshot snapshot, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return _printer.PrintAsync(snapshot, ct);
    }

    public Task<bool> PrintAsync(TimetablePrintRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        return PrintAsync(
            TimetablePdfSnapshot.Capture(
                request,
                request.CapturedAt ?? TimeProvider.System.GetLocalNow()),
            ct);
    }

    public async Task<bool> PrintPreparedAsync(
        Func<TimetablePdfSnapshot> captureSelection,
        ISchoolIdentityStore? identityStore = null,
        CancellationToken ct = default)
    {
        TimetablePdfSnapshot? snapshot = await PrepareSnapshotAsync(
            DocumentOutputTarget.Print,
            captureSelection,
            identityStore ?? _identityStore,
            ct).ConfigureAwait(true);
        return snapshot is not null && await PrintAsync(snapshot, ct).ConfigureAwait(true);
    }

    public Task<PreviewAdmission> PreviewPdfAsync(
        Func<TimetablePdfSnapshot> captureSelection,
        IDocumentOutputService documents,
        ISchoolIdentityStore? identityStore = null,
        CancellationToken ct = default) =>
        OpenPreparedPdfAsync(
            captureSelection,
            documents,
            identityStore ?? _identityStore,
            ct);

    public static Task<TimetablePdfSnapshot?> PrepareSnapshotAsync(
        DocumentOutputTarget target,
        Func<TimetablePdfSnapshot> captureSelection,
        ISchoolIdentityStore? identityStore,
        CancellationToken ct = default) =>
        DocumentSnapshotFactory.PrepareAsync(
            target,
            new DocumentSnapshotPreparation<TimetablePdfSnapshot>
            {
                CaptureSelection = captureSelection,
                IdentityStore = identityStore,
                AttachBranding = static (snapshot, branding) => snapshot with { Branding = branding },
                AllowEmpty = true,
            },
            ct);

    public static async Task<PreviewAdmission> OpenPreparedPdfAsync(
        Func<TimetablePdfSnapshot> captureSelection,
        IDocumentOutputService documents,
        ISchoolIdentityStore? identityStore,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(documents);
        TimetablePdfSnapshot? snapshot = await PrepareSnapshotAsync(
            DocumentOutputTarget.Pdf,
            captureSelection,
            identityStore,
            ct).ConfigureAwait(true);
        if (snapshot is null)
        {
            return PreviewAdmission.Cancelled;
        }

        var document = new TimetablePdfDocument(snapshot);
        return await documents.TryOpenPreviewAsync(
            new PdfPreviewRequest(document.Metadata, document, document.InputSize),
            ct).ConfigureAwait(true);
    }

    public Task<bool> ExportTeachersXmlAsync(ITimetableWorkspace workspace, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ct.ThrowIfCancellationRequested();
        bool dirty = workspace.IsDirty;
        byte[] bytes = TimetableXmlExporter.ExportBytes(workspace.DraftDocument.Clone(), dirty);
        return SaveAsync(bytes, "teachers-timetable.xml", "XML (*.xml)|*.xml", ct);
    }

    public Task<bool> ExportChangesAsync(ITimetableWorkspace workspace, TimetableChangeReportFormat format, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ct.ThrowIfCancellationRequested();
        bool dirty = workspace.IsDirty;
        var document = workspace.DraftDocument.Clone();
        byte[] bytes = format switch
        {
            TimetableChangeReportFormat.Csv => TimetableCsvChangeReportExporter.ExportBytes(workspace.GetChangeReport().ToArray(), document,
                new TimetableCsvExportOptions(UseArabicHeaders: true, SchoolYear: workspace.SchoolYear, CycleCode: workspace.CycleCode, Actor: _actor.Current.Username ?? "")),
            TimetableChangeReportFormat.Json => Encoding.UTF8.GetBytes(TimetableJsonChangeReportExporter.Export(document, workspace.PendingOperations.ToArray(), workspace.CommittedOperations.ToArray(), workspace.SchoolYear, workspace.CycleCode, _actor.Current.Username, dirty)),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
        return format == TimetableChangeReportFormat.Csv
            ? SaveAsync(bytes, "timetable-changes.csv", "CSV (*.csv)|*.csv", ct)
            : SaveAsync(bytes, "timetable-changes.json", "JSON (*.json)|*.json", ct);
    }

    private async Task<bool> SaveAsync(byte[] bytes, string fileName, string filter, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string? path = _picker.ChooseFile(fileName, filter);
        if (path is null)
        {
            return false;
        }
        await TimetableExportWriter.WriteAsync(path, bytes, ct).ConfigureAwait(true);
        return true;
    }
}

public static class TimetableOutputServiceCollectionExtensions
{
    public static IServiceCollection AddTimetableOutputServices(this IServiceCollection services)
    {
        services.AddTransient<ITimetablePrintService, FlowDocumentTimetablePrintService>();
        services.AddTransient<ITimetableSaveFilePicker, TimetableSaveFilePicker>();
        services.AddTransient<ITimetableOutputService, TimetableOutputService>();
        return services;
    }
}

