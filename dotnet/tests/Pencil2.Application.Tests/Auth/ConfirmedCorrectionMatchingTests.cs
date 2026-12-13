using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Auth;

public sealed class ConfirmedCorrectionMatchingTests
{
    private const string HistoricalYear = "2025/2026";
    private const string Cycle = "qualifiant";

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 6, 1, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Session : ICorrectionSession
    {
        public ActorContext Current { get; set; } = new(7, Cycle, new HashSet<string> { Roles.Directeur });
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, HistoricalYear);
    }

    private static readonly TimeProvider Clock = new FixedClock();

    private static CorrectionOperation SampleOperation(string? digest = null) =>
        ConfirmedCorrectionMatching.BuildOperation(
            "grade.update",
            HistoricalYear,
            Cycle,
            Capability.GradesWrite,
            "GradeRecord",
            "42",
            relatedSection: "A",
            inputDigest: digest ?? "DIGEST");

    private static ConfirmedCorrection Confirm(Session session, CorrectionOperation operation, string reason)
    {
        CorrectionExecution execution = new(session, Clock);
        PendingCorrection pending = execution.Prepare(operation);
        return pending.Confirm(reason);
    }

    [Fact]
    public void ComputeInputDigestMatchesTheCanonicalSha256JsonFormula()
    {
        var payload = new { GradeId = 42, Proposed = 16.5, Note = "test" };

        string digest = ConfirmedCorrectionMatching.ComputeInputDigest(payload);

        byte[] expectedBytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        string expected = Convert.ToHexString(SHA256.HashData(expectedBytes));
        Assert.Equal(expected, digest);
    }

    [Fact]
    public void GradeCorrectionForUsesTheCanonicalConstructionAndLegacyDigest()
    {
        var request = new GradeCorrectionRequest(
            42, HistoricalYear, Cycle, "S1", "Math", "MATH", "EXAM_1", "1", "A",
            10.0, null, new DateTime(2025, 11, 5, 12, 0, 0, DateTimeKind.Utc),
            16.0, null, "reason", "HASH");

        CorrectionOperation operation = GradeCorrection.For(request, Cycle);

        // The centralization must keep the digest byte-identical to the previous
        // inline formula so existing confirmations keep matching.
        byte[] legacyBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.GradeId,
            request.SchoolYear,
            request.CycleCode,
            request.StudentCode,
            request.Subject,
            request.SubjectCode,
            request.Assessment,
            request.Semester,
            request.Section,
            request.ExpectedGrade,
            request.ExpectedAbsence,
            request.ExpectedUpdatedAt,
            request.ExpectedStateHash,
            request.ProposedGrade,
            request.ProposedAbsence,
        });
        string legacyDigest = Convert.ToHexString(SHA256.HashData(legacyBytes));

        Assert.Equal(legacyDigest, operation.Target.InputDigest);
        Assert.Equal(
            ConfirmedCorrectionMatching.BuildOperation(
                GradeCorrection.Operation, HistoricalYear, Cycle, Capability.GradesWrite,
                "GradeRecord", "42", relatedSection: "A", inputDigest: legacyDigest),
            operation);
    }

    [Fact]
    public void GradeTeacherCorrectionForUsesTheCanonicalConstructionAndLegacyDigest()
    {
        var reviewed = new ReviewedTeacherTarget(2, "New Teacher", HistoricalYear, true, 10, Cycle, true);
        var request = new GradeTeacherCorrectionRequest(
            42, HistoricalYear, Cycle, "S1", "Math", "MATH", "EXAM_1", "1", "A",
            1, "Old Teacher", "unresolved", new DateTime(2025, 11, 5, 12, 0, 0, DateTimeKind.Utc),
            2, "New Teacher", reviewed, "reason", "HASH");

        CorrectionOperation operation = GradeTeacherCorrection.For(request, Cycle);

        byte[] legacyBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.GradeId,
            request.SchoolYear,
            request.CycleCode,
            request.StudentCode,
            request.Subject,
            request.SubjectCode,
            request.Assessment,
            request.Semester,
            request.Section,
            request.ExpectedTeacherId,
            request.ExpectedTeacherName,
            request.ExpectedTeacherResolution,
            request.ExpectedUpdatedAt,
            request.ExpectedStateHash,
            request.ProposedTeacherId,
            request.ProposedTeacherName,
            request.ReviewedTarget,
        });
        string legacyDigest = Convert.ToHexString(SHA256.HashData(legacyBytes));

        Assert.Equal(legacyDigest, operation.Target.InputDigest);
        Assert.Equal(
            ConfirmedCorrectionMatching.BuildOperation(
                GradeTeacherCorrection.Operation, HistoricalYear, Cycle, Capability.GradesWrite,
                "GradeRecord", "42", relatedSection: "A", inputDigest: legacyDigest),
            operation);
    }

    [Fact]
    public void MatchesExactlyAcceptsTheExactOperationAndTrimmedReason()
    {
        var session = new Session();
        CorrectionOperation operation = SampleOperation();
        using ConfirmedCorrection confirmation = Confirm(session, operation, "  verified reason  ");

        Assert.True(ConfirmedCorrectionMatching.MatchesExactly(confirmation, operation, "verified reason"));
        Assert.True(ConfirmedCorrectionMatching.MatchesExactly(confirmation, operation, "  verified reason "));
        Assert.True(ConfirmedCorrectionMatching.MatchesOperation(confirmation, operation));
    }

    [Theory]
    [InlineData("reason", "other reason")]       // reason mismatch
    [InlineData("target", null)]                 // different entity id
    [InlineData("digest", null)]                 // different payload digest
    [InlineData("year", null)]                   // different historical data school year
    [InlineData("cycle", null)]                  // different cycle
    [InlineData("capability", null)]             // different capability
    [InlineData("name", null)]                   // different operation name
    [InlineData("section", null)]                // different related section
    public void MatchesExactlyRejectsAnyMismatchedDimension(string dimension, string? reason)
    {
        var session = new Session();
        CorrectionOperation operation = SampleOperation();
        using ConfirmedCorrection confirmation = Confirm(session, operation, "verified reason");

        CorrectionOperation mutated = dimension switch
        {
            "target" => operation with { Target = operation.Target with { EntityId = "43" } },
            "digest" => operation with { Target = operation.Target with { InputDigest = "OTHER" } },
            "year" => operation with { SchoolYear = "2024/2025" },
            "cycle" => operation with { CycleCode = "secondary_collegial" },
            "capability" => operation with { Capability = Capability.TeachersWrite },
            "name" => operation with { Name = "grade.teacher.update" },
            "section" => operation with { Target = operation.Target with { RelatedSection = "B" } },
            _ => operation,
        };

        Assert.False(ConfirmedCorrectionMatching.MatchesExactly(
            confirmation, mutated, reason ?? "verified reason"));
    }

    [Theory]
    [InlineData("context-generation")] // year switch published after confirmation
    [InlineData("login-generation")]   // sign-out / re-login after confirmation
    [InlineData("actor")]              // a different user is now signed in
    [InlineData("cycle")]              // actor cycle changed after confirmation
    [InlineData("revoked")]            // required capability revoked after confirmation
    public void MatchesExactlyFailsClosedAfterTheSessionChanges(string scenario)
    {
        var session = new Session();
        CorrectionOperation operation = SampleOperation();
        using ConfirmedCorrection confirmation = Confirm(session, operation, "verified reason");

        switch (scenario)
        {
            case "context-generation":
                session.CorrectionStamp = new CorrectionSessionStamp(1, 2, HistoricalYear);
                break;
            case "login-generation":
                session.CorrectionStamp = new CorrectionSessionStamp(2, 1, HistoricalYear);
                break;
            case "actor":
                session.Current = new ActorContext(8, Cycle, new HashSet<string> { Roles.Directeur });
                break;
            case "cycle":
                session.Current = new ActorContext(7, "secondary_collegial", new HashSet<string> { Roles.Directeur });
                break;
            case "revoked":
                session.Current = new ActorContext(7, Cycle, new HashSet<string>());
                break;
        }

        // Session invalidity is fail-closed: the shared routine surfaces the same
        // InvalidOperationException as ConfirmedCorrection.Matches.
        Assert.Throws<InvalidOperationException>(
            () => ConfirmedCorrectionMatching.MatchesExactly(confirmation, operation, "verified reason"));
    }

    [Fact]
    public void MatchesOperationThrowsAfterTheConfirmationIsDisposed()
    {
        var session = new Session();
        CorrectionOperation operation = SampleOperation();
        ConfirmedCorrection confirmation = Confirm(session, operation, "verified reason");
        confirmation.Dispose();

        Assert.Throws<InvalidOperationException>(
            () => ConfirmedCorrectionMatching.MatchesExactly(confirmation, operation, "verified reason"));
    }

    [Fact]
    public void RequireExactMatchThrowsTheGivenMessageOnMismatch()
    {
        var session = new Session();
        CorrectionOperation operation = SampleOperation();
        using ConfirmedCorrection confirmation = Confirm(session, operation, "verified reason");

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => ConfirmedCorrectionMatching.RequireExactMatch(
                confirmation,
                operation with { Target = operation.Target with { EntityId = "43" } },
                "verified reason",
                "custom failure message"));
        Assert.Equal("custom failure message", ex.Message);

        // And does not throw for the exact match.
        ConfirmedCorrectionMatching.RequireExactMatch(confirmation, operation, "verified reason", "unused");
    }

    [Fact]
    public void BuildOperationValidatesRequiredFields()
    {
        Assert.Throws<ArgumentException>(
            () => ConfirmedCorrectionMatching.BuildOperation("", HistoricalYear, Cycle, Capability.GradesWrite, "GradeRecord", "42"));
        Assert.Throws<ArgumentException>(
            () => ConfirmedCorrectionMatching.BuildOperation("op", HistoricalYear, Cycle, Capability.GradesWrite, "", "42"));
        Assert.Throws<ArgumentException>(
            () => ConfirmedCorrectionMatching.BuildOperation("op", HistoricalYear, Cycle, Capability.GradesWrite, "GradeRecord", " "));
    }

    [Fact]
    public void GradeOperationEntityIdUsesInvariantCulture()
    {
        CorrectionOperation operation = ConfirmedCorrectionMatching.BuildOperation(
            "op", HistoricalYear, Cycle, Capability.GradesWrite, "GradeRecord",
            42.ToString(CultureInfo.InvariantCulture));
        Assert.Equal("42", operation.Target.EntityId);
    }
}
