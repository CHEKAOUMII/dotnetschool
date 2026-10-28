# Task 10: Term Calendar Data (D-SA3, D-SA4) Blueprint & Test Suite

## 1. Overview & Architectural Context

This document provides the complete technical design, domain contracts, evaluation logic, migration specification, repository port, and test suite for **Task 10 (Term Calendar Data and Rules)** of the `school-architecture-plan.md`, fulfilling:
- **D-SA3 (Term Calendar):** Introduces audited `school_terms` data (`id`, `school_year`, `cycle_code`, `code`, `name_ar`, `name_fr`, `sort_order`, `start_date`, `end_date`, `council_date`, `state`, `reopen_until`, `state_changed_by_user_id`, `state_changed_at`, `state_reason`, soft delete). Uniqueness is enforced on `(school_year, cycle_code, code)` for live rows. `code` aligns directly with `GradeRecord.Semester` ("1", "2").
- **D-SA4 (Term Lock Rules):**
  - **Grades:** A write or delete whose `Semester` matches a closed term is refused with `TERM_CLOSED`. If terms are configured and the semester is unknown/empty, refused with `PERIOD_UNKNOWN`.
  - **Dated Absences:** Writes to `Absence.AbsenceDate`, `AbsenceDay.AbsenceDate`, and `ClassSessionStatus.SessionDate` are refused when the date falls inside a closed term of the same year and cycle (`TERM_CLOSED`).
  - **Monthly Absences:** Refused when any day of that month falls inside a closed term (`TERM_CLOSED`).
  - **Year-Wide Replacements/Deletions:** Refused while any term of that year and cycle is closed (`TERM_CLOSED`).
- **Ground Rule 7:** Follows strict migration sequencing. Task 6 introduces `0013_SchoolYears`; Task 10 introduces `0014_SchoolTerms`. This migration is designed here as a complete specification and will be applied when Task 6 completes.

---

## 2. Domain Model Design

### 2.1 State Enum & Domain Record (`Pencil2.Domain.Calendar`)

```csharp
namespace Pencil2.Domain.Calendar;

/// <summary>
/// Lifecycle state of a school term (D-SA3).
/// </summary>
public enum SchoolTermState
{
    Open,
    Closed,
    Reopened,
}

/// <summary>
/// Domain representation of a school term within an academic year and cycle (D-SA3).
/// Immutable record used by services, evaluators, and the calendar snapshot.
/// </summary>
public sealed record SchoolTerm(
    long Id,
    string SchoolYear,
    string CycleCode,
    string Code,
    string NameAr,
    string? NameFr,
    int SortOrder,
    DateOnly StartDate,
    DateOnly EndDate,
    DateOnly? CouncilDate = null,
    SchoolTermState State = SchoolTermState.Open,
    DateTime? ReopenUntil = null,
    long? StateChangedByUserId = null,
    DateTime? StateChangedAt = null,
    string? StateReason = null,
    DateTime? DeletedAt = null)
{
    /// <summary>Returns true if the term has been soft-deleted.</summary>
    public bool IsDeleted => DeletedAt.HasValue;

    /// <summary>
    /// Evaluates the current state of this term at the specified moment (D-SA3).
    /// </summary>
    public SchoolTermState EvaluateState(DateTimeOffset now) =>
        SchoolTermStateEvaluator.EvaluateState(this, now);

    /// <summary>
    /// Returns true if this term permits academic data writes at the specified moment.
    /// </summary>
    public bool IsWritable(DateTimeOffset now) =>
        SchoolTermStateEvaluator.IsWritable(this, now);

    /// <summary>
    /// Returns true if the given calendar date falls within this term's boundaries (inclusive).
    /// </summary>
    public bool ContainsDate(DateOnly date) =>
        date >= StartDate && date <= EndDate;
}
```

### 2.2 Persistent Audited Entity (`SchoolTermRow`)

```csharp
using Pencil2.Domain.Common;

namespace Pencil2.Domain.Calendar;

/// <summary>
/// Persistent audited entity mapping to the `school_terms` table (D-SA3).
/// Soft-deleted, cycle-scoped, and monitored by AuditSaveChangesInterceptor.
/// </summary>
public sealed class SchoolTermRow : AuditableEntity, IAudited, ICycleScoped
{
    public string SchoolYear { get; set; } = string.Empty;

    public string? CycleCode { get; set; }

    public string Code { get; set; } = string.Empty;

    public string NameAr { get; set; } = string.Empty;

    public string? NameFr { get; set; }

    public int SortOrder { get; set; }

    public DateOnly StartDate { get; set; }

    public DateOnly EndDate { get; set; }

    public DateOnly? CouncilDate { get; set; }

    public string State { get; set; } = "open";

    public DateTime? ReopenUntil { get; set; }

    public long? StateChangedByUserId { get; set; }

    public DateTime? StateChangedAt { get; set; }

    public string? StateReason { get; set; }

    /// <summary>
    /// Maps persistent row to the immutable domain record.
    /// </summary>
    public SchoolTerm ToDomain()
    {
        SchoolTermState parsedState = State.Trim().ToLowerInvariant() switch
        {
            "closed" => SchoolTermState.Closed,
            "reopened" => SchoolTermState.Reopened,
            _ => SchoolTermState.Open,
        };

        return new SchoolTerm(
            Id: Id,
            SchoolYear: SchoolYear,
            CycleCode: CycleCode ?? string.Empty,
            Code: Code,
            NameAr: NameAr,
            NameFr: NameFr,
            SortOrder: SortOrder,
            StartDate: StartDate,
            EndDate: EndDate,
            CouncilDate: CouncilDate,
            State: parsedState,
            ReopenUntil: ReopenUntil,
            StateChangedByUserId: StateChangedByUserId,
            StateChangedAt: StateChangedAt,
            StateReason: StateReason,
            DeletedAt: DeletedAt);
    }
}
```

---

## 3. Pure Evaluation Logic: `SchoolTermStateEvaluator`

```csharp
using Pencil2.Domain.Common;

namespace Pencil2.Domain.Calendar;

/// <summary>
/// Outcome of evaluating term lock rules for a grade or absence operation (D-SA3, D-SA4).
/// </summary>
public sealed record TermLockDecision(bool IsLocked, string? Code, string? Reason)
{
    public static TermLockDecision Unlocked { get; } = new(false, null, null);

    public static TermLockDecision TermClosed(string? termName = null) =>
        new(true, "TERM_CLOSED", string.IsNullOrWhiteSpace(termName) ? "الدورة الدراسية مغلقة" : $"الدورة {termName} مغلقة");

    public static TermLockDecision PeriodUnknown { get; } =
        new(true, "PERIOD_UNKNOWN", "رمز الدورة الدراسية غير مسجل في التقويم المدرسي");
}

/// <summary>
/// Pure evaluation logic for school terms, lock rules, and boundary constraints (D-SA3, D-SA4).
/// </summary>
public static class SchoolTermStateEvaluator
{
    /// <summary>
    /// Evaluates the active lifecycle state of a term (D-SA3).
    /// Reopen window takes precedence while reopen_until is in the future.
    /// Once reopen_until has passed, state reverts to Closed.
    /// </summary>
    public static SchoolTermState EvaluateState(SchoolTerm term, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(term);

        // 1. Reopened takes precedence while ReopenUntil is in the future
        if (term.ReopenUntil.HasValue)
        {
            if (now.UtcDateTime < term.ReopenUntil.Value)
            {
                return SchoolTermState.Reopened;
            }

            // Reopen expired -> Closed
            return SchoolTermState.Closed;
        }

        // 2. Explicitly closed
        if (term.State == SchoolTermState.Closed)
        {
            return SchoolTermState.Closed;
        }

        return SchoolTermState.Open;
    }

    /// <summary>
    /// Checks if a term is writable (Open or Reopened).
    /// </summary>
    public static bool IsWritable(SchoolTerm term, DateTimeOffset now) =>
        EvaluateState(term, now) is SchoolTermState.Open or SchoolTermState.Reopened;

    /// <summary>
    /// Finds the term in which a given date falls.
    /// </summary>
    public static SchoolTerm? FindTermForDate(IEnumerable<SchoolTerm> terms, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(terms);
        return terms.FirstOrDefault(t => !t.IsDeleted && t.ContainsDate(date));
    }

    /// <summary>
    /// Evaluates whether a dated event (absence, session status) is locked by a closed term (D-SA4).
    /// </summary>
    public static bool IsDateLocked(IEnumerable<SchoolTerm> terms, DateOnly date, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(terms);
        SchoolTerm? term = FindTermForDate(terms, date);
        if (term is null)
        {
            return false;
        }

        return EvaluateState(term, now) == SchoolTermState.Closed;
    }

    /// <summary>
    /// Evaluates whether any day of the specified calendar month falls within a closed term (D-SA4).
    /// A term ending mid-month locks the entire month under the stricter default.
    /// </summary>
    public static bool IsMonthLocked(IEnumerable<SchoolTerm> terms, int year, int month, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(terms);
        if (month is < 1 or > 12)
        {
            throw new ArgumentOutOfRangeException(nameof(month), "Month must be between 1 and 12.");
        }

        DateOnly monthStart = new DateOnly(year, month, 1);
        DateOnly monthEnd = new DateOnly(year, month, DateTime.DaysInMonth(year, month));

        foreach (SchoolTerm term in terms)
        {
            if (term.IsDeleted)
            {
                continue;
            }

            if (EvaluateState(term, now) == SchoolTermState.Closed)
            {
                // Overlap condition: term.StartDate <= monthEnd && term.EndDate >= monthStart
                if (term.StartDate <= monthEnd && term.EndDate >= monthStart)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Evaluates lock rules for a grade write/delete by its semester code (D-SA3, D-SA4).
    /// Rules:
    /// 1. A year/cycle with no terms locks nothing (returns Unlocked).
    /// 2. If terms exist and code is empty or unmatched -> PERIOD_UNKNOWN.
    /// 3. If matched term is closed -> TERM_CLOSED.
    /// 4. Otherwise -> Unlocked.
    /// </summary>
    public static TermLockDecision EvaluateGradeSemesterLock(
        IReadOnlyCollection<SchoolTerm> terms,
        string? semesterCode,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(terms);

        List<SchoolTerm> liveTerms = terms.Where(t => !t.IsDeleted).ToList();
        if (liveTerms.Count == 0)
        {
            return TermLockDecision.Unlocked;
        }

        if (string.IsNullOrWhiteSpace(semesterCode))
        {
            return TermLockDecision.PeriodUnknown;
        }

        string trimmedCode = semesterCode.Trim();
        SchoolTerm? matching = liveTerms.FirstOrDefault(t => t.Code.Equals(trimmedCode, StringComparison.OrdinalIgnoreCase));
        if (matching is null)
        {
            return TermLockDecision.PeriodUnknown;
        }

        if (EvaluateState(matching, now) == SchoolTermState.Closed)
        {
            return TermLockDecision.TermClosed(matching.NameAr);
        }

        return TermLockDecision.Unlocked;
    }

    /// <summary>
    /// Validates an entire collection of terms for a single cycle and school year (Task 10).
    /// Enforces:
    /// - Dates inside the school year boundaries
    /// - No overlapping dates between terms
    /// - Ordered by sort_order and dates
    /// - Unique codes
    /// </summary>
    public static void ValidateTermsCollection(
        IReadOnlyList<SchoolTerm> terms,
        DateOnly yearStartDate,
        DateOnly yearEndDate)
    {
        ArgumentNullException.ThrowIfNull(terms);

        List<SchoolTerm> liveTerms = terms.Where(t => !t.IsDeleted).ToList();
        if (liveTerms.Count == 0)
        {
            return;
        }

        // 1. Basic date checks & school year boundaries
        for (int i = 0; i < liveTerms.Count; i++)
        {
            SchoolTerm term = liveTerms[i];
            if (term.StartDate > term.EndDate)
            {
                throw new BusinessRuleException(
                    $"تاريخ بداية الدورة ({term.StartDate}) يجب أن يكون قبل تاريخ نهايتها ({term.EndDate})",
                    "INVALID_TERM_DATES");
            }

            if (term.StartDate < yearStartDate || term.EndDate > yearEndDate)
            {
                throw new BusinessRuleException(
                    $"تواريخ الدورة ({term.StartDate} إلى {term.EndDate}) تقع خارج حدود الموسم الدراسي ({yearStartDate} إلى {yearEndDate})",
                    "TERM_DATES_OUTSIDE_YEAR");
            }

            if (term.CouncilDate.HasValue && term.CouncilDate.Value < term.StartDate)
            {
                throw new BusinessRuleException(
                    "تاريخ مداولة مجلس القسم لا يمكن أن يسبق تاريخ بداية الدورة",
                    "INVALID_COUNCIL_DATE");
            }
        }

        // 2. Unique codes
        HashSet<string> seenCodes = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < liveTerms.Count; i++)
        {
            string code = liveTerms[i].Code.Trim();
            if (string.IsNullOrWhiteSpace(code))
            {
                throw new BusinessRuleException("رمز الدورة الدراسية مطلوب", "TERM_CODE_REQUIRED");
            }

            if (!seenCodes.Add(code))
            {
                throw new BusinessRuleException(
                    $"رمز الدورة الدراسية '{code}' مكرر ضمن نفس السلك",
                    "DUPLICATE_TERM_CODE");
            }
        }

        // 3. No date overlap & sorted order
        List<SchoolTerm> sortedByOrder = liveTerms.OrderBy(t => t.SortOrder).ToList();
        for (int i = 0; i < sortedByOrder.Count - 1; i++)
        {
            SchoolTerm current = sortedByOrder[i];
            SchoolTerm next = sortedByOrder[i + 1];

            // Overlap check
            if (current.StartDate <= next.EndDate && current.EndDate >= next.StartDate)
            {
                throw new BusinessRuleException(
                    $"توجد تقاطعات في تواريخ الدورات الدراسية ({current.NameAr} و {next.NameAr})",
                    "TERM_DATES_OVERLAP");
            }

            // Chronological sequence must match sort order
            if (current.StartDate >= next.StartDate || current.EndDate >= next.StartDate)
            {
                throw new BusinessRuleException(
                    "الترتيب الزمني للدورات يجب أن يتطابق مع تسلسل ترتيب العرض (SortOrder)",
                    "TERM_ORDER_MISMATCH");
            }
        }
    }

    /// <summary>
    /// Validates that a term can be edited (D-SA3: closed term cannot be edited until reopened).
    /// </summary>
    public static void ValidateCanEdit(SchoolTerm term, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(term);
        if (EvaluateState(term, now) == SchoolTermState.Closed)
        {
            throw new BusinessRuleException(
                "لا يمكن تعديل دورة دراسية مغلقة قبل إعادة فتحها",
                "TERM_CLOSED_EDIT_LOCKED");
        }
    }

    /// <summary>
    /// Validates that a term can be deleted (D-SA3: cannot delete closed term or term with grades).
    /// </summary>
    public static void ValidateCanDelete(SchoolTerm term, bool hasGrades, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(term);
        if (EvaluateState(term, now) == SchoolTermState.Closed)
        {
            throw new BusinessRuleException(
                "لا يمكن حذف دورة دراسية مغلقة قبل إعادة فتحها",
                "TERM_CLOSED_DELETE_LOCKED");
        }

        if (hasGrades)
        {
            throw new BusinessRuleException(
                "لا يمكن حذف دورة دراسية مسجلة لها نقط",
                "TERM_HAS_GRADES");
        }
    }

    /// <summary>
    /// Validates that a term's code can be changed (D-SA3: code cannot change once any grade uses it).
    /// </summary>
    public static void ValidateCodeChange(SchoolTerm term, string newCode, bool hasGrades)
    {
        ArgumentNullException.ThrowIfNull(term);
        ArgumentNullException.ThrowIfNull(newCode);

        if (hasGrades && !term.Code.Equals(newCode.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessRuleException(
                "لا يمكن تغيير رمز دورة دراسية مرتبطة بنقط مسجلة",
                "TERM_CODE_IN_USE");
        }
    }
}
```

---

## 4. Additive Migration Specification: `0014_SchoolTerms`

### 4.1 Migration File Blueprint (`Pencil2.Infrastructure.Migrations._0014_SchoolTerms`)

```csharp
using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <summary>
    /// Migration 0014: Creates the audited school_terms table with cycle scope,
    /// partial unique index on (school_year, cycle_code, code) for live rows,
    /// and date tracking for class council and term lifecycle state (D-SA3).
    /// </summary>
    public partial class _0014_SchoolTerms : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "school_terms",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    school_year = table.Column<string>(type: "TEXT", nullable: false),
                    cycle_code = table.Column<string>(type: "TEXT", nullable: false),
                    code = table.Column<string>(type: "TEXT", nullable: false),
                    name_ar = table.Column<string>(type: "TEXT", nullable: false),
                    name_fr = table.Column<string>(type: "TEXT", nullable: true),
                    sort_order = table.Column<int>(type: "INTEGER", nullable: false),
                    start_date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    end_date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    council_date = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    state = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "open"),
                    reopen_until = table.Column<DateTime>(type: "TEXT", nullable: true),
                    state_changed_by_user_id = table.Column<long>(type: "INTEGER", nullable: true),
                    state_changed_at = table.Column<DateTime>(type: "TEXT", nullable: true),
                    state_reason = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<DateTime>(type: "TEXT", nullable: false),
                    updated_at = table.Column<DateTime>(type: "TEXT", nullable: false),
                    deleted_at = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_school_terms", x => x.id);
                });

            // Filtered unique index: one code per (school_year, cycle_code) among live rows
            migrationBuilder.CreateIndex(
                name: "IX_school_terms_school_year_cycle_code_code",
                table: "school_terms",
                columns: new[] { "school_year", "cycle_code", "code" },
                unique: true,
                filter: "deleted_at IS NULL");

            // Query index for listing terms by year and cycle
            migrationBuilder.CreateIndex(
                name: "IX_school_terms_school_year_cycle_code",
                table: "school_terms",
                columns: new[] { "school_year", "cycle_code" },
                filter: "deleted_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "school_terms");
        }
    }
}
```

### 4.2 Entity Configuration (`SchoolTermEntityConfiguration`)

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Calendar;

namespace Pencil2.Infrastructure.Data;

public sealed class SchoolTermEntityConfiguration : IEntityTypeConfiguration<SchoolTermRow>
{
    public void Configure(EntityTypeBuilder<SchoolTermRow> builder)
    {
        builder.ToTable("school_terms");

        builder.HasKey(t => t.Id);

        builder.Property(t => t.SchoolYear)
            .HasColumnName("school_year")
            .IsRequired();

        builder.Property(t => t.CycleCode)
            .HasColumnName("cycle_code")
            .IsRequired();

        builder.Property(t => t.Code)
            .HasColumnName("code")
            .IsRequired();

        builder.Property(t => t.NameAr)
            .HasColumnName("name_ar")
            .IsRequired();

        builder.Property(t => t.NameFr)
            .HasColumnName("name_fr");

        builder.Property(t => t.SortOrder)
            .HasColumnName("sort_order")
            .IsRequired();

        builder.Property(t => t.StartDate)
            .HasColumnName("start_date")
            .IsRequired();

        builder.Property(t => t.EndDate)
            .HasColumnName("end_date")
            .IsRequired();

        builder.Property(t => t.CouncilDate)
            .HasColumnName("council_date");

        builder.Property(t => t.State)
            .HasColumnName("state")
            .HasDefaultValue("open")
            .IsRequired();

        builder.Property(t => t.ReopenUntil)
            .HasColumnName("reopen_until");

        builder.Property(t => t.StateChangedByUserId)
            .HasColumnName("state_changed_by_user_id");

        builder.Property(t => t.StateChangedAt)
            .HasColumnName("state_changed_at");

        builder.Property(t => t.StateReason)
            .HasColumnName("state_reason");

        builder.Property(t => t.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.Property(t => t.UpdatedAt)
            .HasColumnName("updated_at")
            .IsRequired();

        builder.Property(t => t.DeletedAt)
            .HasColumnName("deleted_at");

        builder.HasIndex(t => new { t.SchoolYear, t.CycleCode, t.Code })
            .IsUnique()
            .HasFilter("deleted_at IS NULL");

        builder.HasIndex(t => new { t.SchoolYear, t.CycleCode })
            .HasFilter("deleted_at IS NULL");
    }
}
```

---

## 5. Repository Interface & Store Contract

```csharp
namespace Pencil2.Application.Calendar;

/// <summary>
/// Port for persisting and querying school terms and grade associations (D-SA3, Task 10).
/// </summary>
public interface ISchoolTermRepository
{
    /// <summary>Lists live terms for a school year and cycle ordered by sort_order.</summary>
    Task<IReadOnlyList<SchoolTerm>> ListByYearAndCycleAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default);

    /// <summary>Lists all live terms for a school year across all cycles.</summary>
    Task<IReadOnlyList<SchoolTerm>> ListByYearAsync(
        string schoolYear,
        CancellationToken ct = default);

    /// <summary>Finds a term by its primary identifier.</summary>
    Task<SchoolTerm?> FindByIdAsync(
        long id,
        CancellationToken ct = default);

    /// <summary>Finds a live term by unique natural key (school_year, cycle_code, code).</summary>
    Task<SchoolTerm?> FindByCodeAsync(
        string schoolYear,
        string cycleCode,
        string code,
        CancellationToken ct = default);

    /// <summary>
    /// Checks if any grade records reference the specified semester code in the given year and cycle (D-SA3).
    /// </summary>
    Task<bool> HasGradesForTermAsync(
        string schoolYear,
        string cycleCode,
        string code,
        CancellationToken ct = default);

    /// <summary>Inserts a new term, returning its assigned identifier.</summary>
    Task<long> InsertAsync(
        SchoolTerm term,
        CancellationToken ct = default);

    /// <summary>Updates term metadata, dates, or state.</summary>
    Task UpdateAsync(
        SchoolTerm term,
        CancellationToken ct = default);

    /// <summary>Soft-deletes a term by setting deleted_at.</summary>
    Task SoftDeleteAsync(
        long id,
        DateTimeOffset deletedAt,
        CancellationToken ct = default);
}
```

---

## 6. Comprehensive CA1707-Compliant Unit Test Suite

The test suite is placed under `tests/Pencil2.Domain.Tests/Calendar/SchoolTermStateEvaluatorTests.cs`.
It tests all state transitions, date locks, monthly absence overlapping, grade semester evaluations, and collection validations.

```csharp
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Xunit;

namespace Pencil2.Domain.Tests.Calendar;

public sealed class SchoolTermStateEvaluatorTests
{
    private static readonly DateTimeOffset BaselineTime = new(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);

    private static SchoolTerm CreateTerm(
        string code = "1",
        string nameAr = "الدورة الأولى",
        int sortOrder = 1,
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        DateOnly? councilDate = null,
        SchoolTermState state = SchoolTermState.Open,
        DateTime? reopenUntil = null,
        DateTime? deletedAt = null)
    {
        return new SchoolTerm(
            Id: 1,
            SchoolYear: "2026/2027",
            CycleCode: "secondary_collegial",
            Code: code,
            NameAr: nameAr,
            NameFr: null,
            SortOrder: sortOrder,
            StartDate: startDate ?? new DateOnly(2026, 9, 1),
            EndDate: endDate ?? new DateOnly(2027, 1, 31),
            CouncilDate: councilDate ?? new DateOnly(2027, 2, 5),
            State: state,
            ReopenUntil: reopenUntil,
            DeletedAt: deletedAt);
    }

    // -------------------------------------------------------------------------
    // 1. State Evaluation Tests
    // -------------------------------------------------------------------------

    [Fact]
    public void EvaluateStateReturnsOpenByDefault()
    {
        SchoolTerm term = CreateTerm();
        SchoolTermState state = SchoolTermStateEvaluator.EvaluateState(term, BaselineTime);
        Assert.Equal(SchoolTermState.Open, state);
    }

    [Fact]
    public void EvaluateStateReturnsClosedWhenExplicitlyClosed()
    {
        SchoolTerm term = CreateTerm(state: SchoolTermState.Closed);
        SchoolTermState state = SchoolTermStateEvaluator.EvaluateState(term, BaselineTime);
        Assert.Equal(SchoolTermState.Closed, state);
    }

    [Fact]
    public void EvaluateStateReturnsReopenedWhileReopenUntilIsInFuture()
    {
        DateTime reopenExpiry = BaselineTime.UtcDateTime.AddDays(5);
        SchoolTerm term = CreateTerm(state: SchoolTermState.Closed, reopenUntil: reopenExpiry);

        SchoolTermState state = SchoolTermStateEvaluator.EvaluateState(term, BaselineTime);
        Assert.Equal(SchoolTermState.Reopened, state);
    }

    [Fact]
    public void EvaluateStateReturnsClosedWhenReopenUntilHasPassed()
    {
        DateTime reopenExpiry = BaselineTime.UtcDateTime.AddDays(-1);
        SchoolTerm term = CreateTerm(state: SchoolTermState.Closed, reopenUntil: reopenExpiry);

        SchoolTermState state = SchoolTermStateEvaluator.EvaluateState(term, BaselineTime);
        Assert.Equal(SchoolTermState.Closed, state);
    }

    [Fact]
    public void IsWritableReturnsTrueForOpenTerm()
    {
        SchoolTerm term = CreateTerm(state: SchoolTermState.Open);
        Assert.True(SchoolTermStateEvaluator.IsWritable(term, BaselineTime));
    }

    [Fact]
    public void IsWritableReturnsTrueForReopenedTerm()
    {
        DateTime reopenExpiry = BaselineTime.UtcDateTime.AddDays(3);
        SchoolTerm term = CreateTerm(state: SchoolTermState.Closed, reopenUntil: reopenExpiry);
        Assert.True(SchoolTermStateEvaluator.IsWritable(term, BaselineTime));
    }

    [Fact]
    public void IsWritableReturnsFalseForClosedTerm()
    {
        SchoolTerm term = CreateTerm(state: SchoolTermState.Closed);
        Assert.False(SchoolTermStateEvaluator.IsWritable(term, BaselineTime));
    }

    // -------------------------------------------------------------------------
    // 2. Date Lock Tests (Dated Absences & Session Statuses)
    // -------------------------------------------------------------------------

    [Fact]
    public void FindTermForDateReturnsCorrectTermWhenDateIsInside()
    {
        SchoolTerm term1 = CreateTerm(code: "1", startDate: new DateOnly(2026, 9, 1), endDate: new DateOnly(2027, 1, 31));
        SchoolTerm term2 = CreateTerm(code: "2", startDate: new DateOnly(2027, 2, 1), endDate: new DateOnly(2027, 6, 30));

        SchoolTerm? found = SchoolTermStateEvaluator.FindTermForDate(new[] { term1, term2 }, new DateOnly(2026, 11, 20));
        Assert.NotNull(found);
        Assert.Equal("1", found.Code);
    }

    [Fact]
    public void FindTermForDateReturnsNullWhenDateIsOutsideAllTerms()
    {
        SchoolTerm term1 = CreateTerm(code: "1", startDate: new DateOnly(2026, 9, 1), endDate: new DateOnly(2027, 1, 31));
        SchoolTerm? found = SchoolTermStateEvaluator.FindTermForDate(new[] { term1 }, new DateOnly(2027, 7, 15));
        Assert.Null(found);
    }

    [Fact]
    public void IsDateLockedReturnsFalseWhenDateFallsInsideOpenTerm()
    {
        SchoolTerm term = CreateTerm(state: SchoolTermState.Open, startDate: new DateOnly(2026, 9, 1), endDate: new DateOnly(2027, 1, 31));
        bool locked = SchoolTermStateEvaluator.IsDateLocked(new[] { term }, new DateOnly(2026, 10, 15), BaselineTime);
        Assert.False(locked);
    }

    [Fact]
    public void IsDateLockedReturnsTrueWhenDateFallsInsideClosedTerm()
    {
        SchoolTerm term = CreateTerm(state: SchoolTermState.Closed, startDate: new DateOnly(2026, 9, 1), endDate: new DateOnly(2027, 1, 31));
        bool locked = SchoolTermStateEvaluator.IsDateLocked(new[] { term }, new DateOnly(2026, 10, 15), BaselineTime);
        Assert.True(locked);
    }

    [Fact]
    public void IsDateLockedReturnsFalseWhenDateIsOutsideAnyTerm()
    {
        SchoolTerm term = CreateTerm(state: SchoolTermState.Closed, startDate: new DateOnly(2026, 9, 1), endDate: new DateOnly(2027, 1, 31));
        bool locked = SchoolTermStateEvaluator.IsDateLocked(new[] { term }, new DateOnly(2027, 8, 10), BaselineTime);
        Assert.False(locked);
    }

    // -------------------------------------------------------------------------
    // 3. Monthly Absence Lock Tests (Stricter Default)
    // -------------------------------------------------------------------------

    [Fact]
    public void IsMonthLockedReturnsTrueWhenMonthIsEntirelyInsideClosedTerm()
    {
        SchoolTerm term = CreateTerm(state: SchoolTermState.Closed, startDate: new DateOnly(2026, 9, 1), endDate: new DateOnly(2027, 1, 31));
        bool locked = SchoolTermStateEvaluator.IsMonthLocked(new[] { term }, 2026, 10, BaselineTime);
        Assert.True(locked);
    }

    [Fact]
    public void IsMonthLockedReturnsTrueWhenClosedTermEndsMidMonth()
    {
        // Term ends on 15 January 2027; January 2027 has days in closed term
        SchoolTerm term = CreateTerm(state: SchoolTermState.Closed, startDate: new DateOnly(2026, 9, 1), endDate: new DateOnly(2027, 1, 15));
        bool locked = SchoolTermStateEvaluator.IsMonthLocked(new[] { term }, 2027, 1, BaselineTime);
        Assert.True(locked);
    }

    [Fact]
    public void IsMonthLockedReturnsTrueWhenClosedTermStartsMidMonth()
    {
        // Term starts on 20 February 2027; February 2027 has days in closed term
        SchoolTerm term = CreateTerm(state: SchoolTermState.Closed, startDate: new DateOnly(2027, 2, 20), endDate: new DateOnly(2027, 6, 30));
        bool locked = SchoolTermStateEvaluator.IsMonthLocked(new[] { term }, 2027, 2, BaselineTime);
        Assert.True(locked);
    }

    [Fact]
    public void IsMonthLockedReturnsFalseWhenClosedTermDoesNotOverlapMonth()
    {
        SchoolTerm term = CreateTerm(state: SchoolTermState.Closed, startDate: new DateOnly(2026, 9, 1), endDate: new DateOnly(2027, 1, 31));
        bool locked = SchoolTermStateEvaluator.IsMonthLocked(new[] { term }, 2027, 3, BaselineTime);
        Assert.False(locked);
    }

    // -------------------------------------------------------------------------
    // 4. Grade Semester Lock Tests
    // -------------------------------------------------------------------------

    [Fact]
    public void EvaluateGradeSemesterLockReturnsUnlockedWhenNoTermsExist()
    {
        TermLockDecision decision = SchoolTermStateEvaluator.EvaluateGradeSemesterLock(
            Array.Empty<SchoolTerm>(),
            semesterCode: "1",
            now: BaselineTime);

        Assert.False(decision.IsLocked);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EvaluateGradeSemesterLockReturnsPeriodUnknownWhenSemesterCodeIsEmpty(string? invalidCode)
    {
        SchoolTerm term = CreateTerm(code: "1");
        TermLockDecision decision = SchoolTermStateEvaluator.EvaluateGradeSemesterLock(
            new[] { term },
            semesterCode: invalidCode,
            now: BaselineTime);

        Assert.True(decision.IsLocked);
        Assert.Equal("PERIOD_UNKNOWN", decision.Code);
    }

    [Fact]
    public void EvaluateGradeSemesterLockReturnsPeriodUnknownWhenSemesterCodeDoesNotMatchAnyTerm()
    {
        SchoolTerm term = CreateTerm(code: "1");
        TermLockDecision decision = SchoolTermStateEvaluator.EvaluateGradeSemesterLock(
            new[] { term },
            semesterCode: "3",
            now: BaselineTime);

        Assert.True(decision.IsLocked);
        Assert.Equal("PERIOD_UNKNOWN", decision.Code);
    }

    [Fact]
    public void EvaluateGradeSemesterLockReturnsTermClosedWhenMatchingTermIsClosed()
    {
        SchoolTerm term = CreateTerm(code: "1", state: SchoolTermState.Closed);
        TermLockDecision decision = SchoolTermStateEvaluator.EvaluateGradeSemesterLock(
            new[] { term },
            semesterCode: "1",
            now: BaselineTime);

        Assert.True(decision.IsLocked);
        Assert.Equal("TERM_CLOSED", decision.Code);
    }

    [Fact]
    public void EvaluateGradeSemesterLockReturnsUnlockedWhenMatchingTermIsOpen()
    {
        SchoolTerm term = CreateTerm(code: "1", state: SchoolTermState.Open);
        TermLockDecision decision = SchoolTermStateEvaluator.EvaluateGradeSemesterLock(
            new[] { term },
            semesterCode: "1",
            now: BaselineTime);

        Assert.False(decision.IsLocked);
    }

    // -------------------------------------------------------------------------
    // 5. Term Collection Validation Tests
    // -------------------------------------------------------------------------

    [Fact]
    public void ValidateTermsCollectionPassesForValidChronologicalTerms()
    {
        SchoolTerm term1 = CreateTerm(code: "1", sortOrder: 1, startDate: new DateOnly(2026, 9, 1), endDate: new DateOnly(2027, 1, 31));
        SchoolTerm term2 = CreateTerm(code: "2", sortOrder: 2, startDate: new DateOnly(2027, 2, 1), endDate: new DateOnly(2027, 6, 30));

        SchoolTermStateEvaluator.ValidateTermsCollection(
            new[] { term1, term2 },
            yearStartDate: new DateOnly(2026, 9, 1),
            yearEndDate: new DateOnly(2027, 7, 31));
    }

    [Fact]
    public void ValidateTermsCollectionThrowsWhenTermStartDateIsBeforeYearStartDate()
    {
        SchoolTerm term1 = CreateTerm(code: "1", startDate: new DateOnly(2026, 8, 15), endDate: new DateOnly(2027, 1, 31));

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(() =>
            SchoolTermStateEvaluator.ValidateTermsCollection(
                new[] { term1 },
                yearStartDate: new DateOnly(2026, 9, 1),
                yearEndDate: new DateOnly(2027, 7, 31)));

        Assert.Equal("TERM_DATES_OUTSIDE_YEAR", ex.Code);
    }

    [Fact]
    public void ValidateTermsCollectionThrowsWhenTermEndDateIsAfterYearEndDate()
    {
        SchoolTerm term1 = CreateTerm(code: "1", startDate: new DateOnly(2026, 9, 1), endDate: new DateOnly(2027, 8, 15));

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(() =>
            SchoolTermStateEvaluator.ValidateTermsCollection(
                new[] { term1 },
                yearStartDate: new DateOnly(2026, 9, 1),
                yearEndDate: new DateOnly(2027, 7, 31)));

        Assert.Equal("TERM_DATES_OUTSIDE_YEAR", ex.Code);
    }

    [Fact]
    public void ValidateTermsCollectionThrowsWhenTermStartDateIsAfterEndDate()
    {
        SchoolTerm term1 = CreateTerm(code: "1", startDate: new DateOnly(2027, 2, 1), endDate: new DateOnly(2026, 12, 1));

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(() =>
            SchoolTermStateEvaluator.ValidateTermsCollection(
                new[] { term1 },
                yearStartDate: new DateOnly(2026, 9, 1),
                yearEndDate: new DateOnly(2027, 7, 31)));

        Assert.Equal("INVALID_TERM_DATES", ex.Code);
    }

    [Fact]
    public void ValidateTermsCollectionThrowsWhenCouncilDateIsBeforeStartDate()
    {
        SchoolTerm term1 = CreateTerm(
            code: "1",
            startDate: new DateOnly(2026, 9, 1),
            endDate: new DateOnly(2027, 1, 31),
            councilDate: new DateOnly(2026, 8, 20));

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(() =>
            SchoolTermStateEvaluator.ValidateTermsCollection(
                new[] { term1 },
                yearStartDate: new DateOnly(2026, 9, 1),
                yearEndDate: new DateOnly(2027, 7, 31)));

        Assert.Equal("INVALID_COUNCIL_DATE", ex.Code);
    }

    [Fact]
    public void ValidateTermsCollectionThrowsWhenTermDatesOverlap()
    {
        SchoolTerm term1 = CreateTerm(code: "1", sortOrder: 1, startDate: new DateOnly(2026, 9, 1), endDate: new DateOnly(2027, 2, 15));
        SchoolTerm term2 = CreateTerm(code: "2", sortOrder: 2, startDate: new DateOnly(2027, 2, 1), endDate: new DateOnly(2027, 6, 30));

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(() =>
            SchoolTermStateEvaluator.ValidateTermsCollection(
                new[] { term1, term2 },
                yearStartDate: new DateOnly(2026, 9, 1),
                yearEndDate: new DateOnly(2027, 7, 31)));

        Assert.Equal("TERM_DATES_OVERLAP", ex.Code);
    }

    [Fact]
    public void ValidateTermsCollectionThrowsWhenDuplicateTermCodesExistInCycle()
    {
        SchoolTerm term1 = CreateTerm(code: "1", sortOrder: 1, startDate: new DateOnly(2026, 9, 1), endDate: new DateOnly(2027, 1, 31));
        SchoolTerm term2 = CreateTerm(code: "1", sortOrder: 2, startDate: new DateOnly(2027, 2, 1), endDate: new DateOnly(2027, 6, 30));

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(() =>
            SchoolTermStateEvaluator.ValidateTermsCollection(
                new[] { term1, term2 },
                yearStartDate: new DateOnly(2026, 9, 1),
                yearEndDate: new DateOnly(2027, 7, 31)));

        Assert.Equal("DUPLICATE_TERM_CODE", ex.Code);
    }

    [Fact]
    public void ValidateTermsCollectionThrowsWhenSortOrderDoesNotMatchDateSequence()
    {
        // Term 1 has higher sort order than Term 2 but starts earlier
        SchoolTerm term1 = CreateTerm(code: "1", sortOrder: 2, startDate: new DateOnly(2026, 9, 1), endDate: new DateOnly(2027, 1, 31));
        SchoolTerm term2 = CreateTerm(code: "2", sortOrder: 1, startDate: new DateOnly(2027, 2, 1), endDate: new DateOnly(2027, 6, 30));

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(() =>
            SchoolTermStateEvaluator.ValidateTermsCollection(
                new[] { term1, term2 },
                yearStartDate: new DateOnly(2026, 9, 1),
                yearEndDate: new DateOnly(2027, 7, 31)));

        Assert.Equal("TERM_ORDER_MISMATCH", ex.Code);
    }

    // -------------------------------------------------------------------------
    // 6. Mutation Constraints Tests
    // -------------------------------------------------------------------------

    [Fact]
    public void ValidateCanEditThrowsWhenTermIsClosed()
    {
        SchoolTerm term = CreateTerm(state: SchoolTermState.Closed);

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(() =>
            SchoolTermStateEvaluator.ValidateCanEdit(term, BaselineTime));

        Assert.Equal("TERM_CLOSED_EDIT_LOCKED", ex.Code);
    }

    [Fact]
    public void ValidateCanEditPassesWhenTermIsOpenOrReopened()
    {
        SchoolTerm openTerm = CreateTerm(state: SchoolTermState.Open);
        SchoolTermStateEvaluator.ValidateCanEdit(openTerm, BaselineTime);

        DateTime futureExpiry = BaselineTime.UtcDateTime.AddDays(7);
        SchoolTerm reopenedTerm = CreateTerm(state: SchoolTermState.Closed, reopenUntil: futureExpiry);
        SchoolTermStateEvaluator.ValidateCanEdit(reopenedTerm, BaselineTime);
    }

    [Fact]
    public void ValidateCanDeleteThrowsWhenTermIsClosed()
    {
        SchoolTerm term = CreateTerm(state: SchoolTermState.Closed);

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(() =>
            SchoolTermStateEvaluator.ValidateCanDelete(term, hasGrades: false, now: BaselineTime));

        Assert.Equal("TERM_CLOSED_DELETE_LOCKED", ex.Code);
    }

    [Fact]
    public void ValidateCanDeleteThrowsWhenTermHasGrades()
    {
        SchoolTerm term = CreateTerm(state: SchoolTermState.Open);

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(() =>
            SchoolTermStateEvaluator.ValidateCanDelete(term, hasGrades: true, now: BaselineTime));

        Assert.Equal("TERM_HAS_GRADES", ex.Code);
    }

    [Fact]
    public void ValidateCanDeletePassesWhenTermIsOpenAndHasNoGrades()
    {
        SchoolTerm term = CreateTerm(state: SchoolTermState.Open);
        SchoolTermStateEvaluator.ValidateCanDelete(term, hasGrades: false, now: BaselineTime);
    }

    [Fact]
    public void ValidateCodeChangeThrowsWhenTermHasGradesAndCodeChanges()
    {
        SchoolTerm term = CreateTerm(code: "1");

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(() =>
            SchoolTermStateEvaluator.ValidateCodeChange(term, newCode: "S1", hasGrades: true));

        Assert.Equal("TERM_CODE_IN_USE", ex.Code);
    }

    [Fact]
    public void ValidateCodeChangeAllowsSameCodeWhenTermHasGrades()
    {
        SchoolTerm term = CreateTerm(code: "1");
        SchoolTermStateEvaluator.ValidateCodeChange(term, newCode: "1", hasGrades: true);
    }

    [Fact]
    public void ValidateCodeChangeAllowsCodeChangeWhenTermHasNoGrades()
    {
        SchoolTerm term = CreateTerm(code: "1");
        SchoolTermStateEvaluator.ValidateCodeChange(term, newCode: "S1", hasGrades: false);
    }
}
```
