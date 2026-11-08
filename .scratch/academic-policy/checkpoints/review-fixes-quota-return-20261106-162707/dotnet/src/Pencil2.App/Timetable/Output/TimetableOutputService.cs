using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable.Output;

public enum TimetableChangeReportFormat { Csv, Json }

public interface ITimetableOutputService
{
    Task<bool> PrintAsync(TimetablePrintRequest request, CancellationToken ct = default);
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

public sealed class TimetableOutputService(
    ITimetablePrintService printer, IMessageService messages, IActorProvider actor, ITimetableSaveFilePicker picker) : ITimetableOutputService
{
    public Task<bool> PrintAsync(TimetablePrintRequest request, CancellationToken ct = default) => printer.PrintAsync(request, ct);

    public Task<bool> ExportTeachersXmlAsync(ITimetableWorkspace workspace, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        bool dirty = workspace.IsDirty;
        byte[] bytes = TimetableXmlExporter.ExportBytes(workspace.DraftDocument.Clone(), dirty);
        return SaveAsync(bytes, dirty, "teachers-timetable.xml", "XML (*.xml)|*.xml", ct);
    }

    public Task<bool> ExportChangesAsync(ITimetableWorkspace workspace, TimetableChangeReportFormat format, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        bool dirty = workspace.IsDirty;
        var document = workspace.DraftDocument.Clone();
        byte[] bytes = format switch
        {
            TimetableChangeReportFormat.Csv => TimetableCsvChangeReportExporter.ExportBytes(workspace.GetChangeReport().ToArray(), document,
                new TimetableCsvExportOptions(UseArabicHeaders: true, SchoolYear: workspace.SchoolYear, CycleCode: workspace.CycleCode, Actor: actor.Current.Username ?? "")),
            TimetableChangeReportFormat.Json => Encoding.UTF8.GetBytes(TimetableJsonChangeReportExporter.Export(document, workspace.PendingOperations.ToArray(), workspace.CommittedOperations.ToArray(), workspace.SchoolYear, workspace.CycleCode, actor.Current.Username, dirty)),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
        return format == TimetableChangeReportFormat.Csv
            ? SaveAsync(bytes, dirty, "timetable-changes.csv", "CSV (*.csv)|*.csv", ct)
            : SaveAsync(bytes, dirty, "timetable-changes.json", "JSON (*.json)|*.json", ct);
    }

    private async Task<bool> SaveAsync(byte[] bytes, bool dirty, string fileName, string filter, CancellationToken ct)
    {
        if (dirty)
        {
            var confirmation = await messages.ConfirmAsync(new ConfirmRequest("تصدير المسودة", "يتضمن التصدير تعديلات غير محفوظة. هل تريد المتابعة؟", ConfirmType.Warning), ct);
            if (!confirmation.Confirmed)
            {
                return false;
            }
        }
        ct.ThrowIfCancellationRequested();
        string? path = picker.ChooseFile(fileName, filter);
        if (path is null)
        {
            return false;
        }
        await File.WriteAllBytesAsync(path, bytes, ct);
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

