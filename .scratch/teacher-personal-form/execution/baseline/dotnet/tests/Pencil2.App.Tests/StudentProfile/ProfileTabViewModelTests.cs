using System.Text.Json.Nodes;
using Pencil2.App.StudentProfile.Tabs;
using Pencil2.Domain.Profile;
using Xunit;

namespace Pencil2.App.Tests.StudentProfile;

public sealed class ProfileTabViewModelTests
{
    [Theory]
    [InlineData("economic", "{\"eco_status\":\"poor\",\"family_size\":\"4\",\"support_programs\":[\"meal\"],\"notes\":\"x\"}")]
    [InlineData("social", "{\"family_status\":\"widow\",\"social_risks\":[\"vagrancy\"],\"notes\":\"x\"}")]
    [InlineData("health", "{\"health_gen\":\"bad\",\"mood\":2,\"psych_symptoms\":[\"anxiety\"],\"psych_notes\":\"private\"}")]
    [InlineData("followup", "{\"guardian_name\":\"x\",\"last_contact\":\"2026-10-30\",\"actions_taken\":[\"family_notice\"]}")]
    [InlineData("guidance", "{\"current_stream\":\"sp\",\"lit_arabic\":\"14.5\",\"alignment_score\":70,\"source_subjects\":[\"ar:Arabic\"]}")]
    public void AllowedValuesRoundTripAndUnknownKeysAreDiscarded(string tab, string json)
    {
        ProfileTabViewModel vm = tab switch
        {
            "economic" => new EconomicTabViewModel(),
            "social" => new SocialTabViewModel(),
            "health" => new HealthTabViewModel(),
            "followup" => new FollowupTabViewModel(),
            "guidance" => new GuidanceTabViewModel(),
            _ => throw new ArgumentOutOfRangeException(nameof(tab)),
        };
        JsonObject input = JsonNode.Parse(json)!.AsObject();
        input["unknown"] = "discard";
        vm.Load(input.ToJsonString());
        input.Remove("unknown");
        Assert.True(JsonNode.DeepEquals(input, JsonNode.Parse(vm.ToJson())));
    }

    [Theory]
    [InlineData("economic")]
    [InlineData("social")]
    [InlineData("health")]
    [InlineData("followup")]
    [InlineData("guidance")]
    public void EveryAllowlistedFieldRoundTrips(string tab)
    {
        ProfileTabViewModel vm = tab switch
        {
            "economic" => new EconomicTabViewModel(), "social" => new SocialTabViewModel(),
            "health" => new HealthTabViewModel(), "followup" => new FollowupTabViewModel(),
            "guidance" => new GuidanceTabViewModel(), _ => throw new ArgumentOutOfRangeException(nameof(tab)),
        };
        HashSet<string> arrays = ["support_programs", "unmet_needs", "social_risks", "learning_disorders", "substances", "psych_symptoms", "actions_taken", "source_subjects"];
        JsonObject expected = new();
        foreach (string key in ProfileTabs.Allowlist[tab])
        {
            expected[key] = arrays.Contains(key) ? new JsonArray("value") : JsonValue.Create("value");
        }
        vm.Load(expected.ToJsonString());
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(vm.ToJson())));
    }

    [Theory]
    [InlineData("suicidal_ideation")]
    [InlineData("psychosis")]
    [InlineData("dissociation")]
    public void OwnerApprovedSymptomsAreSelectableAndPersist(string symptom)
    {
        var health = new HealthTabViewModel();
        health.PsychSymptoms.Single(x => x.Option.Value == symptom).IsSelected = true;
        var saved = JsonNode.Parse(health.ToJson())!["psych_symptoms"]!.AsArray();
        Assert.Contains(saved, x => x!.GetValue<string>() == symptom);
    }

    [Fact]
    public void RadioOptionsTrackTheTypedValueAndRemainExclusive()
    {
        var economic = new EconomicTabViewModel();
        economic.Load("{\"eco_status\":\"avg\"}");
        var options = economic.RadioGroups["eco_status"];
        Assert.True(options.Single(option => option.Option.Value == "avg").IsSelected);
        options.Single(option => option.Option.Value == "poor").IsSelected = true;
        Assert.Equal("poor", economic.EcoStatus);
        Assert.Single(options, option => option.IsSelected);
    }

    [Fact]
    public void SelectingKnownSymptomPreservesUnrecognizedStoredSymptoms()
    {
        var health = new HealthTabViewModel();
        health.Load("{\"psych_symptoms\":[\"legacy_symptom\"]}");
        health.PsychSymptoms.Single(x => x.Option.Value == "anxiety").IsSelected = true;
        var saved = JsonNode.Parse(health.ToJson())!["psych_symptoms"]!.AsArray();
        Assert.Contains(saved, x => x!.GetValue<string>() == "legacy_symptom");
        Assert.Contains(saved, x => x!.GetValue<string>() == "anxiety");
    }

    [Fact]
    public void GuidanceKeepsManualGradesUntilExplicitRefreshAndSavesAnalysis()
    {
        var guidance = new GuidanceTabViewModel();
        guidance.Load("{\"current_stream\":\"sp\",\"lit_arabic\":\"8\"}");
        var grades = new Dictionary<string, double> { ["اللغة العربية"] = 15, ["الرياضيات"] = 10 };
        guidance.FillFromGrades(grades, "2BACSP1", overwrite: false);
        Assert.Equal(8, guidance.LitArabic);
        Assert.Equal(10, guidance.SciMath);
        Assert.Contains(guidance.SourceSubjects, source => source.StartsWith("bm-guide-math:", StringComparison.Ordinal));
        guidance.SciMath = 9;
        Assert.DoesNotContain(guidance.SourceSubjects, source => source.StartsWith("bm-guide-math:", StringComparison.Ordinal));
        guidance.UpdateAnalysis(Pencil2.Domain.Grading.CycleCodes.Qualifiant);
        var saved = JsonNode.Parse(guidance.ToJson())!;
        Assert.NotNull(saved["lit_avg"]);
        Assert.NotNull(saved["sci_avg"]);
        Assert.NotNull(saved["alignment_score"]);
        Assert.NotNull(saved["analysis_title"]);
        Assert.NotNull(saved["analysis_body"]);
        guidance.FillFromGrades(grades, "2BACSP1", overwrite: true);
        Assert.Equal(15, guidance.LitArabic);
    }

    [Fact]
    public void ChangesNotifyAndRejectInvalidNumbersAndDates()
    {
        var economic = new EconomicTabViewModel();
        int changes = 0;
        economic.Changed += (_, _) => changes++;
        economic.EcoStatus = "poor";
        economic.SupportPrograms.Single(x => x.Option.Value == "meal").IsSelected = true;
        Assert.Equal(2, changes);
        Assert.Throws<ArgumentOutOfRangeException>(() => economic.DistanceKm = -1);
        var health = new HealthTabViewModel();
        Assert.Throws<ArgumentOutOfRangeException>(() => health.Mood = 6);
        var followup = new FollowupTabViewModel();
        Assert.Throws<ArgumentException>(() => followup.NextDate = "30/10/2026");
    }

    [Fact]
    public void ClearRadioGroupDeselectsOptionsPersistsNullAndNotifiesSummaries()
    {
        var health = new HealthTabViewModel();
        health.HealthGen = "good";
        Assert.Equal("جيدة", health.RadioSelectionLabels["health_gen"]);
        Assert.True(health.ClearRadioGroupCommand.CanExecute("health_gen"));

        int changedCount = 0;
        health.Changed += (_, _) => changedCount++;

        health.ClearRadioGroupCommand.Execute("health_gen");

        Assert.Equal(1, changedCount);
        Assert.Null(health.HealthGen);
        Assert.All(health.RadioGroups["health_gen"], o => Assert.False(o.IsSelected));
        Assert.Equal("لم تسجل المعلومة بعد", health.RadioSelectionLabels["health_gen"]);
        Assert.False(health.ClearRadioGroupCommand.CanExecute("health_gen"));

        // No-op execution fires no signal
        health.ClearRadioGroupCommand.Execute("health_gen");
        Assert.Equal(1, changedCount);

        // Unknown key is non-executable and no-op
        Assert.False(health.ClearRadioGroupCommand.CanExecute("nonexistent_key"));
        health.ClearRadioGroupCommand.Execute("nonexistent_key");
        Assert.Equal(1, changedCount);

        // Serialization roundtrips empty/null and reloads correctly
        string json = health.ToJson();
        var reloaded = new HealthTabViewModel();
        reloaded.Load(json);
        Assert.Null(reloaded.HealthGen);
        Assert.All(reloaded.RadioGroups["health_gen"], o => Assert.False(o.IsSelected));
        Assert.Equal("لم تسجل المعلومة بعد", reloaded.RadioSelectionLabels["health_gen"]);
    }

    [Fact]
    public void RadioSelectionLabelsIdentifiesUnknownValueAndPreservesUnrelatedFields()
    {
        var health = new HealthTabViewModel();
        health.Load("{\"health_gen\":\"alien\",\"sleep\":\"good\",\"psych_symptoms\":[\"legacy_sym\"]}");

        Assert.Contains("alien", health.RadioSelectionLabels["health_gen"]);
        Assert.Contains("غير معروف", health.RadioSelectionLabels["health_gen"]);
        Assert.DoesNotContain("لا يوجد", health.RadioSelectionLabels["health_gen"]);
        Assert.NotEqual("لم تسجل المعلومة بعد", health.RadioSelectionLabels["health_gen"]);
        Assert.Equal("كافٍ", health.RadioSelectionLabels["sleep"]);
        Assert.Contains("legacy_sym", health.SelectedValues("psych_symptoms"));
        Assert.True(health.ClearRadioGroupCommand.CanExecute("health_gen"));

        health.ClearRadioGroupCommand.Execute("health_gen");
        Assert.Null(health.HealthGen);
        Assert.Equal("لم تسجل المعلومة بعد", health.RadioSelectionLabels["health_gen"]);
        Assert.Equal("good", health.Sleep);
        Assert.Equal("كافٍ", health.RadioSelectionLabels["sleep"]);
        Assert.Contains("legacy_sym", health.SelectedValues("psych_symptoms"));
    }

    [Fact]
    public void NotesAreAcknowledgedWithoutExpandingTheirContentsIntoTheSummary()
    {
        var health = new HealthTabViewModel
        {
            HealthNotes = "تفاصيل صحية مطولة",
            PsychNotes = "تفاصيل جلسة خاصة",
        };
        Assert.Contains("توجد ملاحظات صحية", health.HealthSummary);
        Assert.DoesNotContain(health.HealthNotes, health.HealthSummary);
        Assert.Contains("توجد ملاحظات نفسية", health.PsychSummary);
        Assert.DoesNotContain(health.PsychNotes, health.PsychSummary);
    }

    [Fact]
    public void HealthAndPsychSummariesRefreshOnLoadScaleAndRadioUpdates()
    {
        var health = new HealthTabViewModel();
        Assert.Equal("لا توجد بيانات صحية مسجلة بعد", health.HealthSummary);
        Assert.Equal("لا توجد بيانات نفسية مسجلة بعد", health.PsychSummary);

        health.HealthGen = "good";
        Assert.Contains("الحالة العامة: جيدة", health.HealthSummary);
        Assert.Contains("لم تسجل:", health.HealthSummary);
        Assert.Contains("الإعاقة", health.HealthSummary);

        health.Mood = 4;
        Assert.Contains("المزاج: جيد", health.PsychSummary);
        Assert.Contains("لم تسجل:", health.PsychSummary);

        // Empty multiselect collections must not claim a confirmed negative
        Assert.DoesNotContain("لا توجد أعراض", health.PsychSummary);
        Assert.DoesNotContain("لا توجد صعوبات", health.HealthSummary);

        // Load refreshes both summaries
        health.Load("{\"mood\":5,\"disability\":\"none\"}");
        Assert.Contains("المزاج: ممتاز", health.PsychSummary);
        Assert.Contains("الإعاقة: لا يوجد", health.HealthSummary);
    }
}
