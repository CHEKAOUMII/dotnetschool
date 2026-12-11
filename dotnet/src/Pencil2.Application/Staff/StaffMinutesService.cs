using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Staff;

public sealed class StaffMinutesService(
    ITeacherRepository teachers,
    ISettingsStore settings,
    IAcademicWriteGuard guard,
    IUnitOfWork unit)
{
    public AcademicWriteDecision GetWriteDecision(string schoolYear) =>
        guard.Evaluate(AcademicWriteIntent.ForYear(Capability.StaffWrite, schoolYear));

    public Task<IReadOnlyList<Teacher>> ListEmployeesAsync(string schoolYear, CancellationToken ct) =>
        Task.Run<IReadOnlyList<Teacher>>(() => teachers.List(schoolYear, ct)
            .Where(teacher => teacher.Active).ToArray(), ct);

    public async Task<StaffMinutesLayout?> LoadLayoutAsync(StaffMinutesKind kind, CancellationToken ct)
    {
        string? saved = await settings.GetAsync(LayoutKey(kind), ct).ConfigureAwait(false);
        if (TryDeserializeValidLayout(saved) is { } layout)
        {
            return layout;
        }

        string? legacy = await settings.GetAsync(LegacyLayoutKey(kind), ct).ConfigureAwait(false);
        return TryDeserializeValidLayout(legacy);
    }

    public Task SaveLayoutAsync(string schoolYear, StaffMinutesKind kind, StaffMinutesLayout layout, CancellationToken ct)
    {
        guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, schoolYear));
        if (!layout.IsValid)
        {
            throw new BusinessRuleException("يجب أن يتضمن ترتيب الأعمدة الاسم الكامل دون تكرار الأعمدة.");
        }

        string key = LayoutKey(kind);
        string payload = JsonSerializer.Serialize(layout);
        return unit.ExecuteAsync(token => settings.SetAsync(key, payload, token), ct);
    }

    private static StaffMinutesLayout? TryDeserializeValidLayout(string? saved)
    {
        if (saved is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<StaffMinutesLayout>(saved) is { IsValid: true } layout
                ? layout
                : null;
        }
        catch (JsonException)
        {
            // Recover with the standard columns if a preference cannot be read.
            return null;
        }
    }

    private static string LayoutKey(StaffMinutesKind kind) => kind switch
    {
        StaffMinutesKind.TeachingEntry => "staffMinutes.teachingEntryLayout",
        StaffMinutesKind.AdministrationEntry => "staffMinutes.adminEntryLayout",
        StaffMinutesKind.TeachingExit => "staffMinutes.teachingExitLayout",
        StaffMinutesKind.AdministrationExit => "staffMinutes.adminExitLayout",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static string LegacyLayoutKey(StaffMinutesKind kind) => kind switch
    {
        StaffMinutesKind.TeachingEntry or StaffMinutesKind.AdministrationEntry => "staffMinutes.entryLayout",
        StaffMinutesKind.TeachingExit or StaffMinutesKind.AdministrationExit => "staffMinutes.exitLayout",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}
