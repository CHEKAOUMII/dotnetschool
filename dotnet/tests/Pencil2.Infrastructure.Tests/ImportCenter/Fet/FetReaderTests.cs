using System.Security.Cryptography;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.ImportCenter.Readers;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter.Fet;

public sealed class FetReaderTests
{
    [Fact]
    public void CanReadRecognizesFetAndXmlExtensionsCaseInsensitively()
    {
        var reader = new FetReader();

        Assert.True(reader.CanRead("schedule.FET"));
        Assert.True(reader.CanRead("schedule.XML"));
        Assert.False(reader.CanRead("schedule.csv"));
    }

    [Fact]
    public async Task FetProjectLoadsItsNamedCompanionAndEmitsRowsAndIntegrityMetadata()
    {
        string projectPath = FixturePath("FetReaderExact", "mini.fet");
        string companionPath = FixturePath("FetReaderExact", "mini_activities.xml");

        ImportReadResult readResult = await new FetReader().ReadWithMetadataAsync(projectPath);

        ImportRow row = Assert.Single(readResult.Rows);
        Assert.Equal("CIN001", row.Values["teacher_raw"]);
        Assert.Equal("الاثنين", row.Values["day_ar"]);
        Assert.Equal("morning", row.Values["period"]);
        Assert.Equal("H3", row.Values["slot_key"]);
        Assert.Equal("0014", row.Values["subject_raw"]);
        Assert.NotEqual("0014", row.Values["subject"]);
        Assert.Equal("2A31101110:G1", row.Values["students"]);
        Assert.Equal("2A31101110:G1", row.Values["students_all"]);
        Assert.Equal("2A31101110", row.Values["class"]);
        Assert.Equal(CycleCodes.Collegial, row.Values["class_cycle"]);
        Assert.Equal(CycleCodes.Collegial, row.Values["class_cycles"]);
        Assert.Equal("known", row.Values["class_cycle_status"]);
        Assert.Equal("Room A", row.Values["room"]);
        Assert.Equal("201", row.Values["activity_id"]);
        Assert.Equal("LANG", row.Values["tag"]);

        Assert.Equal("fet+activities", readResult.Metadata["format"]);
        Assert.Equal("5.27.3-morocco", readResult.Metadata["fet_version"]);
        Assert.Equal("12345A", readResult.Metadata["school_code"]);
        Assert.Equal("massar", readResult.Metadata["source_kind"]);
        Assert.Equal("1", readResult.Metadata["slots"]);
        Assert.Equal(Path.GetFullPath(companionPath), readResult.Metadata["companion_path"]);
        Assert.Equal(await Sha256Async(companionPath), readResult.Metadata["companion_sha256"]);
    }

    [Fact]
    public async Task MassarYearLevelStudentSetGetsItsCycleFromTheYear()
    {
        ImportReadResult readResult = await new FetReader().ReadWithMetadataAsync(
            FixturePath("massar-mini.fet"));

        ImportRow row = Assert.Single(readResult.Rows);
        Assert.Equal("2A31101110", row.Values["students"]);
        Assert.Equal("2A31101110", row.Values["class"]);
        Assert.Equal(CycleCodes.Collegial, row.Values["class_cycle"]);
    }

    [Fact]
    public async Task JointActivitySetsAreEachClassifiedWithConflictStatusWhateverTheOrder()
    {
        ImportReadResult readResult = await new FetReader().ReadWithMetadataAsync(
            FixturePath("FetReaderJointConflict", "mini.fet"));

        Assert.Equal(5, readResult.Rows.Count);

        ImportRow joint = readResult.Rows[0];
        Assert.Equal("2A31101110:G1 + TCSF-1:G1", joint.Values["students_all"]);
        Assert.Equal(
            $"{CycleCodes.Collegial} + {CycleCodes.Qualifiant}",
            joint.Values["class_cycles"]);
        Assert.Equal("conflict", joint.Values["class_cycle_status"]);
        Assert.Equal(string.Empty, joint.Values["class_cycle"]);

        ImportRow jointReversed = readResult.Rows[1];
        Assert.Equal(
            $"{CycleCodes.Qualifiant} + {CycleCodes.Collegial}",
            jointReversed.Values["class_cycles"]);
        Assert.Equal("conflict", jointReversed.Values["class_cycle_status"]);
        Assert.Equal(string.Empty, jointReversed.Values["class_cycle"]);

        // A shape-valid Massar year is authoritative for its unrecognized group.
        ImportRow inheritedYear = readResult.Rows[2];
        Assert.Equal(CycleCodes.Collegial, inheritedYear.Values["class_cycles"]);
        Assert.Equal("known", inheritedYear.Values["class_cycle_status"]);
        Assert.Equal(CycleCodes.Collegial, inheritedYear.Values["class_cycle"]);
        Assert.Equal("XYZ-9", inheritedYear.Values["class"]);

        // `3APIC` is a collegial year, never the `3A` Massar prefix.
        ImportRow apicYear = readResult.Rows[3];
        Assert.Equal(CycleCodes.Collegial, apicYear.Values["class_cycles"]);
        Assert.Equal("known", apicYear.Values["class_cycle_status"]);

        // A Massar qualifiant year over a collegial group is a within-set conflict.
        ImportRow conflictingSet = readResult.Rows[4];
        Assert.Equal("conflict", conflictingSet.Values["class_cycles"]);
        Assert.Equal("conflict", conflictingSet.Values["class_cycle_status"]);
        Assert.Equal(string.Empty, conflictingSet.Values["class_cycle"]);
    }

    [Fact]
    public async Task FetOutputNamingFindsTheStrippedActivitiesCompanion()
    {
        string projectPath = FixturePath("FetReaderOutput", "mini_data_and_timetable.fet");

        ImportReadResult readResult = await new FetReader().ReadWithMetadataAsync(projectPath);

        Assert.Single(readResult.Rows);
        Assert.Equal(
            Path.GetFullPath(FixturePath("FetReaderOutput", "mini_activities.xml")),
            readResult.Metadata["companion_path"]);
    }

    [Fact]
    public async Task FallbackFindsTheSingleActivitiesFileWhoseIdsBelongToTheProject()
    {
        string projectPath = FixturePath("FetReaderFallback", "custom.fet");

        ImportReadResult readResult = await new FetReader().ReadWithMetadataAsync(projectPath);

        Assert.Single(readResult.Rows);
        Assert.Equal(
            Path.GetFullPath(FixturePath("FetReaderFallback", "fallback_activities.xml")),
            readResult.Metadata["companion_path"]);
    }

    [Fact]
    public async Task DirectActivitiesInputFindsItsPreferredFetProjectAndStagesItsHash()
    {
        string activitiesPath = FixturePath("FetReaderOutput", "mini_activities.xml");
        string projectPath = FixturePath("FetReaderOutput", "mini_data_and_timetable.fet");

        ImportReadResult readResult = await new FetReader().ReadWithMetadataAsync(activitiesPath);

        Assert.Single(readResult.Rows);
        Assert.Equal("fet+activities", readResult.Metadata["format"]);
        Assert.Equal(Path.GetFullPath(projectPath), readResult.Metadata["companion_path"]);
        Assert.Equal(await Sha256Async(projectPath), readResult.Metadata["companion_sha256"]);
    }

    [Fact]
    public async Task DirectActivitiesInputFallsBackToTheOnlyFetProjectInItsFolder()
    {
        string activitiesPath = FixturePath("FetReaderDirectFallback", "other_activities.xml");

        ImportReadResult readResult = await new FetReader().ReadWithMetadataAsync(activitiesPath);

        Assert.Single(readResult.Rows);
        Assert.Equal(
            Path.GetFullPath(FixturePath("FetReaderDirectFallback", "mini.fet")),
            readResult.Metadata["companion_path"]);
    }

    [Fact]
    public async Task SolvedFetProjectNeedsNoCompanion()
    {
        string projectPath = FixturePath("fet-mini.fet");

        ImportReadResult readResult = await new FetReader().ReadWithMetadataAsync(projectPath);

        Assert.Equal(9, readResult.Rows.Count);
        Assert.Equal("fet", readResult.Metadata["format"]);
        Assert.Equal("fet", readResult.Metadata["source_kind"]);
        Assert.False(readResult.Metadata.ContainsKey("companion_path"));
        Assert.False(readResult.Metadata.ContainsKey("companion_sha256"));
    }

    [Fact]
    public async Task TeachersTimetableRootUsesTheLegacyReaderPath()
    {
        string path = FixturePath("fet-mini_teachers.xml");

        ImportReadResult readResult = await new FetReader().ReadWithMetadataAsync(path);

        Assert.Equal(9, readResult.Rows.Count);
        Assert.Equal("teachers_xml", readResult.Metadata["format"]);
        Assert.False(readResult.Metadata.ContainsKey("companion_path"));
    }

    [Fact]
    public async Task UnsolvedProjectWithoutActivitiesCompanionHasSpecificFailureCode()
    {
        ImportReadException exception = await Assert.ThrowsAsync<ImportReadException>(
            () => new FetReader().ReadWithMetadataAsync(FixturePath("FetReaderUnsolved", "mini.fet")));

        Assert.Equal(ImportErrorCodes.FetNotSolved, exception.Code);
    }

    [Fact]
    public async Task PartialActivitiesCompanionStillReportsAnUnsolvedProject()
    {
        ImportReadException exception = await Assert.ThrowsAsync<ImportReadException>(
            () => new FetReader().ReadWithMetadataAsync(FixturePath("FetReaderPartial", "partial.fet")));

        Assert.Equal(ImportErrorCodes.FetNotSolved, exception.Code);
    }

    [Fact]
    public async Task TeacherlessActivityStillProducesAValidationRow()
    {
        ImportReadResult readResult = await new FetReader().ReadWithMetadataAsync(
            FixturePath("FetReaderNoTeacher", "mini.fet"));

        ImportRow row = Assert.Single(readResult.Rows);
        Assert.Equal(string.Empty, row.Values["teacher_raw"]);
        Assert.Equal("201", row.Values["activity_id"]);
    }

    [Fact]
    public async Task DirectActivitiesWithoutProjectHasSpecificFailureCode()
    {
        ImportReadException exception = await Assert.ThrowsAsync<ImportReadException>(
            () => new FetReader().ReadWithMetadataAsync(
                FixturePath("FetReaderMissing", "activities_activities.xml")));

        Assert.Equal(ImportErrorCodes.FetCompanionMissing, exception.Code);
    }

    [Theory]
    [InlineData("FetReaderBadId")]
    [InlineData("FetReaderBadToken")]
    public async Task InvalidCompanionIdsOrTokensAreRejectedAsMismatch(string fixtureFolder)
    {
        ImportReadException exception = await Assert.ThrowsAsync<ImportReadException>(
            () => new FetReader().ReadWithMetadataAsync(FixturePath(fixtureFolder, "mini.fet")));

        Assert.Equal(ImportErrorCodes.FetCompanionMismatch, exception.Code);
    }

    [Fact]
    public async Task UnsupportedXmlRootHasSpecificFailureCode()
    {
        ImportReadException exception = await Assert.ThrowsAsync<ImportReadException>(
            () => new FetReader().ReadWithMetadataAsync(FixturePath("ppr-wrong-root.xml")));

        Assert.Equal(ImportErrorCodes.FetUnsupportedFile, exception.Code);
    }

    private static string FixturePath(params string[] parts)
    {
        string[] pathParts =
        [
            AppContext.BaseDirectory,
            "..",
            "..",
            "..",
            "ImportCenter",
            "Fixtures",
            .. parts,
        ];
        return Path.GetFullPath(Path.Combine(pathParts));
    }

    private static async Task<string> Sha256Async(string path)
    {
        byte[] fileBytes = await File.ReadAllBytesAsync(path);
        return Convert.ToHexString(SHA256.HashData(fileBytes));
    }
}
