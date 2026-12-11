using System.Reflection;
using Pencil2.Application.ImportCenter;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class ImportErrorCodesTests
{
    [Fact]
    public void PprAndFetCodesAreStableAndHaveMessageKeys()
    {
        string[] expected =
        [
            "PPR_MISSING",
            "PPR_INVALID",
            "PPR_DUPLICATE",
            "PPR_STORED_CONFLICT",
            "TEACHER_NAME_MISSING",
            "PPR_NOT_MINISTRY_FILE",
            "PPR_CYCLE_EMPTY",
            "PPR_CYCLE_UNKNOWN",
            "PPR_CYCLE_NOT_IN_INSTITUTION",
            "PPR_FUNCTION_EMPTY",
            "PPR_TEACHER_NO_SERVICE",
            "PPR_DATE_OUT_OF_RANGE",
            "PPR_OTHER_SCHOOL",
            "PPR_NOT_IN_FILE",
            "FET_NOT_SOLVED",
            "FET_UNSUPPORTED_FILE",
            "FET_UNSUPPORTED_MODE",
            "FET_COMPANION_MISSING",
            "FET_COMPANION_MISMATCH",
            "FET_DAY_UNKNOWN",
            "FET_HOUR_OUT_OF_RANGE",
            "FET_SLOT_CONFLICT",
            "FET_ACTIVITY_NO_TEACHER",
            "FET_TEACHER_UNMATCHED",
            "FET_TEACHER_AMBIGUOUS",
            "FET_TEACHER_PLACEHOLDER",
            "FET_SUBJECT_CODE_UNKNOWN",
            "FET_CLASS_CYCLE_UNKNOWN",
            "FET_OTHER_CYCLE_SKIPPED",
            "FET_REPLACES_EXISTING",
        ];
        string[] actual = typeof(ImportErrorCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .Where(code => code.StartsWith("PPR_", StringComparison.Ordinal)
                || code.StartsWith("FET_", StringComparison.Ordinal)
                || code == "TEACHER_NAME_MISSING")
            .OrderBy(code => code, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expected.OrderBy(code => code, StringComparer.Ordinal), actual);
        Assert.Equal("TIMETABLE_UNAVAILABLE", ImportErrorCodes.TimetableUnavailable);
        Assert.Equal(
            "Import_Error_FET_OTHER_CYCLE_SKIPPED",
            ImportErrorCodes.MessageKey(ImportErrorCodes.FetOtherCycleSkipped));
    }
}
