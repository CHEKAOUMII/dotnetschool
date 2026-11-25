using Pencil2.Application.StageRules;
using Pencil2.Application.StageRules.Packages;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.StageRules;

public sealed class CalculationPolicyTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(9.99)]
    [InlineData(10)]
    [InlineData(12)]
    [InlineData(14)]
    [InlineData(16)]
    [InlineData(20)]
    public void DefaultPolicyMatchesLegacyBandsAndPassBoundary(double average)
    {
        CalculationPolicy policy = CalculationPolicy.Legacy(1, 1, CycleCodes.Qualifiant) with { IsLegacy = false };
        Assert.Equal(StageThresholds.ResolveMentionBand(average, CycleCodes.Qualifiant), policy.Mention(average));
        Assert.Equal(StageThresholds.ResolveGradeComment(average, CycleCodes.Qualifiant), policy.Comment(average));
        Assert.Equal(StageThresholds.IsPassingAverage(average), policy.IsPassing(average));
    }

    [Fact]
    public void FutureYearIsRefusedEvenWithExplicitDate()
    {
        var clock = new FixedDateClock(new DateOnly(2026, 11, 5));
        Assert.Null(CalculationReferenceDate.Resolve("2027/2028", new DateOnly(2027, 9, 1), clock));
    }

    [Fact]
    public void CompleteLegacyCalculationsPreserveExportGateAndProvenance()
    {
        var policy = CalculationPolicy.Legacy(1, 1, CycleCodes.Qualifiant);
        var context = new GradingContextInput
        {
            CycleCode = CycleCodes.Qualifiant,
            RuleSet = new RuleSetPayload
            {
                RuleSet = new StageRuleSet { Id = 1, Revision = 1 },
                CalculationPolicy = policy,
                Coefficients =
                [
                    new CoefficientRuleRow { RuleSetId = 1, CycleCode = CycleCodes.Qualifiant,
                        LevelCode = "*", StreamCode = "*", SubjectCode = "MATH", Coefficient = 1 },
                ],
            },
        };
        var averages = Pencil2.Application.Grades.StudentAverages.ComputeStudentAverages(
            [new GradeRecord { Subject = "الرياضيات", Semester = "1", Grade = 12 }], "TCS", context);

        Assert.Equal(12, averages.General);
        Assert.False(averages.Incomplete);
        Assert.False(averages.Metadata.OfficialExportBlocked);
        Assert.Equal("legacy", averages.Metadata.Status);
        Assert.True(averages.Metadata.Policy!.IsLegacy);
    }

    [Fact]
    public void LegacyUnavailableCycleDoesNotBorrowQualifiantBands()
    {
        CalculationPolicy policy = CalculationPolicy.Legacy(1, 1, CycleCodes.Collegial);
        Assert.False(policy.Mention(12).Ok);
        Assert.False(policy.Comment(12).Ok);
        Assert.Equal(RulePackageFormat.SupportedAlgorithm, policy.Algorithm);
    }

    [Fact]
    public void ResolveCurrentYearReturnsClockDate()
    {
        var clock = new FixedDateClock(new DateOnly(2026, 11, 5));
        CalculationReferenceDateSelection? sel = CalculationReferenceDate.Resolve("2026/2027", clock: clock);
        Assert.NotNull(sel);
        Assert.Equal(new DateOnly(2026, 11, 5), sel.Date);
        Assert.Equal(CalculationReferenceDate.SourceCurrentDate, sel.SourceKind);
        Assert.False(sel.IsExplicit);
        Assert.False(sel.IsHistoricalDefault);
        Assert.Equal("05/11/2026 (تاريخ اليوم)", sel.DisplayText);
    }

    [Fact]
    public void ResolveHistoricalYearWithoutExplicitDateReturnsJuly31Default()
    {
        var clock = new FixedDateClock(new DateOnly(2026, 11, 5));
        CalculationReferenceDateSelection? sel = CalculationReferenceDate.Resolve("2024/2025", clock: clock);
        Assert.NotNull(sel);
        Assert.Equal(new DateOnly(2025, 7, 31), sel.Date);
        Assert.Equal(CalculationReferenceDate.SourceYearEndDefault, sel.SourceKind);
        Assert.False(sel.IsExplicit);
        Assert.True(sel.IsHistoricalDefault);
        Assert.Contains("نهاية السنة الدراسية", sel.DisplayText);
    }

    [Fact]
    public void ResolveHistoricalYearWithExplicitDateReturnsExplicitSelection()
    {
        var clock = new FixedDateClock(new DateOnly(2026, 11, 5));
        var explicitDate = new DateOnly(2025, 2, 10);
        CalculationReferenceDateSelection? sel = CalculationReferenceDate.Resolve("2024/2025", explicitDate: explicitDate, clock: clock);
        Assert.NotNull(sel);
        Assert.Equal(explicitDate, sel.Date);
        Assert.Equal(CalculationReferenceDate.SourceExplicit, sel.SourceKind);
        Assert.True(sel.IsExplicit);
        Assert.False(sel.IsHistoricalDefault);
        Assert.Contains("تاريخ محدد", sel.DisplayText);
    }

    [Fact]
    public void ResolveHistoricalYearWithExplicitDateOutsideYearReturnsNull()
    {
        var clock = new FixedDateClock(new DateOnly(2026, 11, 5));
        var outOfRangeDate = new DateOnly(2026, 2, 10);
        CalculationReferenceDateSelection? sel = CalculationReferenceDate.Resolve("2024/2025", explicitDate: outOfRangeDate, clock: clock);
        Assert.Null(sel);
    }

    [Fact]
    public void ResolveFutureYearReturnsNull()
    {
        var clock = new FixedDateClock(new DateOnly(2026, 11, 5));
        CalculationReferenceDateSelection? sel = CalculationReferenceDate.Resolve("2028/2029", clock: clock);
        Assert.Null(sel);
    }

    [Theory]
    [InlineData("2025-06-30", 2025, 6, 30)]
    [InlineData("30/06/2025", 2025, 6, 30)]
    [InlineData("30-06-2025", 2025, 6, 30)]
    public void TryParseDateValidFormatsParsesCorrectly(string input, int year, int month, int day)
    {
        DateOnly? parsed = CalculationReferenceDate.TryParseDate(input);
        Assert.NotNull(parsed);
        Assert.Equal(new DateOnly(year, month, day), parsed.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("invalid-date")]
    [InlineData("2025-13-45")]
    public void TryParseDateInvalidFormatsReturnsNull(string input)
    {
        Assert.Null(CalculationReferenceDate.TryParseDate(input));
    }

    [Fact]
    public void CustomPolicyCustomPassMarkAndMentionsEvaluatesCorrectly()
    {
        string gradingJson = """
        {
          "passMark": 11.5,
          "scaleMax": 20.0,
          "mentionBands": [
            { "key": "excellent", "min": 16.0, "max": 20.0, "label": "ممتاز جدا" },
            { "key": "vgood", "min": 14.0, "max": 16.0, "label": "جيد جدا" },
            { "key": "good", "min": 11.5, "max": 14.0, "label": "مستحسن" },
            { "key": "passable", "min": 0.0, "max": 11.5, "label": "ضعيف" }
          ],
          "commentBands": [
            { "key": "honor", "min": 11.5, "max": 20.0, "label": "لوحة شرف" },
            { "key": "warning", "min": 0.0, "max": 11.5, "label": "تنبيه" }
          ]
        }
        """;

        var record = new PersistedPolicyRecord(
            1, 1, "2024/2025", CycleCodes.Qualifiant, RulePackageFormat.SupportedAlgorithm,
            "2024-09-01", "2025-07-31", RulePackageSourceKinds.Official, "MEMO-123", null, gradingJson);

        CalculationPolicy? policy = PersistedCalculationPolicy.Parse(record);
        Assert.NotNull(policy);
        Assert.False(policy.IsPassing(11.4));
        Assert.True(policy.IsPassing(11.5));
        Assert.True(policy.IsPassing(12.0));

        var bandWeak = policy.Mention(10.0);
        Assert.True(bandWeak.Ok);
        Assert.Equal("ضعيف", bandWeak.Label);

        var bandApproved = policy.Mention(12.0);
        Assert.True(bandApproved.Ok);
        Assert.Equal("مستحسن", bandApproved.Label);

        var commentHonor = policy.Comment(15.0);
        Assert.True(commentHonor.Ok);
        Assert.Equal("لوحة شرف", commentHonor.Label);
    }

    private sealed class FixedDateClock(DateOnly today) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() =>
            new(today.Year, today.Month, today.Day, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
