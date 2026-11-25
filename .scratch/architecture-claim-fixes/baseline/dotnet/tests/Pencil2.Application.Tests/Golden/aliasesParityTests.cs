using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pencil2.Application.Aliases;
using Xunit;

namespace Pencil2.Application.Tests.Golden;

/// <summary>
/// Golden parity for <c>fixtures/golden/aliases.json</c>, produced by running
/// <c>new NameResolver().resolve(input)</c> (<c>js/name-resolver.js</c>) with an
/// empty candidate list, so every golden verdict is unmatched. Arabic inputs
/// for the direct engine tests come from the fixture itself; only the fold and
/// diacritic cases spell Arabic literals.
/// </summary>
public sealed class AliasesParityTests
{
    private static readonly string FixturePath = Path.Combine("fixtures", "golden", "aliases.json");
    private static readonly JsonSerializerOptions CompactJson = new() { WriteIndented = false };

    public static IEnumerable<object[]> CaseIndexes()
    {
        string json = LoadFixtureJson();
        using JsonDocument fixture = JsonDocument.Parse(json);
        int count = fixture.RootElement.GetProperty("cases").GetArrayLength();
        for (int index = 0; index < count; index++)
        {
            yield return new object[] { index };
        }
    }

    [Theory]
    [MemberData(nameof(CaseIndexes))]
    public void CaseMatchesGoldenFixture(int index)
    {
        string json = LoadFixtureJson();
        using JsonDocument fixture = JsonDocument.Parse(json);
        JsonElement testCase = fixture.RootElement.GetProperty("cases")[index];
        string input = testCase.GetProperty("input").GetString() ?? string.Empty;

        NameResolver resolver = new(Array.Empty<NameCandidate>());
        NameMatch actual = resolver.Resolve(input);

        Assert.Equal(ToCompactJson(testCase.GetProperty("output")), ToCompactJson(ToJson(actual)));
    }

    [Fact]
    public void FixtureDeclaresAliasesEngineWithSevenUnmatchedCases()
    {
        string json = LoadFixtureJson();
        using JsonDocument fixture = JsonDocument.Parse(json);
        Assert.Equal("aliases", fixture.RootElement.GetProperty("engine").GetString());
        JsonElement cases = fixture.RootElement.GetProperty("cases");
        Assert.Equal(7, cases.GetArrayLength());
        foreach (JsonElement testCase in cases.EnumerateArray())
        {
            JsonElement output = testCase.GetProperty("output");
            Assert.Equal(JsonValueKind.Null, output.GetProperty("candidateId").ValueKind);
            Assert.Equal(0.0, output.GetProperty("confidence").GetDouble());
            Assert.Equal(NameMatchTypes.Unmatched, output.GetProperty("matchType").GetString());
            Assert.True(output.GetProperty("needsReview").GetBoolean());
        }
    }

    [Fact]
    public void NormalizeNameFoldsAlefVariant()
    {
        Assert.Equal(FixtureInput(4), NameResolver.NormalizeName(FixtureInput(3)));
    }

    [Fact]
    public void NormalizeNameLowercasesAndDropsPunctuation()
    {
        Assert.Equal("mr smith", NameResolver.NormalizeName("Mr. Smith"));
        Assert.Equal("mme dupont", NameResolver.NormalizeName("mme Dupont"));
    }

    [Fact]
    public void NormalizeNameStripsDiacritics()
    {
        Assert.Equal("محمد", NameResolver.NormalizeName("مُحَمَّد"));
    }

    [Fact]
    public void NormalizeNameFoldsTaaMarbutaAndAlefMaqsura()
    {
        Assert.Equal("فاطمه", NameResolver.NormalizeName("فاطمة"));
        Assert.Equal("الي", NameResolver.NormalizeName("إلى"));
    }

    [Fact]
    public void NormalizeNameEmptyStaysEmpty()
    {
        Assert.Equal(string.Empty, NameResolver.NormalizeName(null));
        Assert.Equal(string.Empty, NameResolver.NormalizeName(string.Empty));
    }

    [Fact]
    public void ResolveExactMatch()
    {
        NameResolver resolver = new(new List<NameCandidate> { new(1, FixtureInput(4)) });
        NameMatch match = resolver.Resolve(FixtureInput(3));
        Assert.Equal(1, match.CandidateId);
        Assert.Equal(1.0, match.Confidence);
        Assert.Equal(NameMatchTypes.Exact, match.MatchType);
        Assert.Equal(FixtureInput(4), match.NormalizedName);
        Assert.False(match.NeedsReview);
        Assert.Null(match.Candidates);
    }

    [Fact]
    public void ResolveSwappedNames()
    {
        NameResolver resolver = new(new List<NameCandidate> { new(2, "smith mr") });
        NameMatch match = resolver.Resolve("Mr. Smith");
        Assert.Equal(2, match.CandidateId);
        Assert.Equal(0.97, match.Confidence);
        Assert.Equal(NameMatchTypes.Swapped, match.MatchType);
        Assert.Equal("smith mr", match.NormalizedName);
    }

    [Fact]
    public void ResolveStrippedTitle()
    {
        NameResolver resolver = new(new List<NameCandidate> { new(3, FixtureInput(4)) });
        NameMatch match = resolver.Resolve(FixtureInput(2) + " " + FixtureInput(4));
        Assert.Equal(3, match.CandidateId);
        Assert.Equal(0.93, match.Confidence);
        Assert.Equal(NameMatchTypes.Stripped, match.MatchType);
        Assert.Equal(FixtureInput(4), match.NormalizedName);
    }

    [Fact]
    public void ResolveTransliteratedSkeleton()
    {
        NameResolver resolver = new(new List<NameCandidate> { new(5, "abcdefghijklmnop") });
        NameMatch match = resolver.Resolve("abcdefghijklmnoq");
        Assert.Equal(5, match.CandidateId);
        Assert.Equal(0.88, match.Confidence);
        Assert.Equal(NameMatchTypes.Transliterated, match.MatchType);
        Assert.Equal("abcdefghijklmnop", match.NormalizedName);
    }

    [Fact]
    public void ResolveFuzzySingleMatch()
    {
        NameResolver resolver = new(new List<NameCandidate> { new(9, "Jonathan Smith") });
        NameMatch match = resolver.Resolve("Jonathyn Smyth", allowFuzzy: true);
        Assert.Equal(9, match.CandidateId);
        Assert.Equal(1.0 - (2.0 / 14.0), match.Confidence);
        Assert.Equal(NameMatchTypes.Fuzzy, match.MatchType);
        Assert.Equal("Jonathan Smith", match.NormalizedName);
        Assert.False(match.NeedsReview);
        Assert.Null(match.Candidates);
    }

    [Fact]
    public void ResolveFuzzyMultipleMatchesNeedsReview()
    {
        NameResolver resolver = new(new List<NameCandidate>
        {
            new(1, "abcdefgh"),
            new(2, "abcdefgi"),
        });
        NameMatch match = resolver.Resolve("abcdefgx", allowFuzzy: true);
        Assert.Null(match.CandidateId);
        Assert.Equal(NameMatchTypes.Fuzzy, match.MatchType);
        Assert.True(match.NeedsReview);
        Assert.NotNull(match.Candidates);
        Assert.Equal(2, match.Candidates.Count);
        Assert.Equal(1, match.Candidates[0].CandidateId);
        Assert.Equal(0.875, match.Candidates[0].Confidence);
        Assert.Equal("abcdefgh", match.Candidates[0].Name);
        Assert.Equal(2, match.Candidates[1].CandidateId);
        Assert.Equal(0.875, match.Candidates[1].Confidence);
        Assert.Equal("abcdefgi", match.Candidates[1].Name);
    }

    [Fact]
    public void ResolveWithAliasesReturnsAliasVerdict()
    {
        NameResolver resolver = new(new List<NameCandidate> { new(7, FixtureInput(0)) });
        List<NameAlias> aliases = new() { new(NameResolver.NormalizeName(FixtureInput(4)), 7) };
        NameMatch match = resolver.ResolveWithAliases(FixtureInput(4), aliases);
        Assert.Equal(7, match.CandidateId);
        Assert.Equal(1.0, match.Confidence);
        Assert.Equal(NameMatchTypes.Alias, match.MatchType);
        Assert.Equal(FixtureInput(0), match.NormalizedName);
        Assert.False(match.NeedsReview);
    }

    [Fact]
    public void ResolveWithAliasesFallsBackToResolve()
    {
        NameResolver resolver = new(new List<NameCandidate> { new(1, FixtureInput(4)) });
        NameMatch withoutRows = resolver.ResolveWithAliases(FixtureInput(3), null);
        Assert.Equal(NameMatchTypes.Exact, withoutRows.MatchType);
        NameMatch withoutHit = resolver.ResolveWithAliases(
            FixtureInput(3),
            new List<NameAlias> { new(NameResolver.NormalizeName(FixtureInput(0)), 7) });
        Assert.Equal(NameMatchTypes.Exact, withoutHit.MatchType);
        Assert.Equal(1, withoutHit.CandidateId);
    }

    [Fact]
    public void ResolveNullOrEmptyIsUnmatched()
    {
        NameResolver resolver = new(Array.Empty<NameCandidate>());
        foreach (string? input in new string?[] { null, string.Empty })
        {
            NameMatch match = resolver.Resolve(input);
            Assert.Null(match.CandidateId);
            Assert.Equal(0.0, match.Confidence);
            Assert.Equal(NameMatchTypes.Unmatched, match.MatchType);
            Assert.Null(match.NormalizedName);
            Assert.True(match.NeedsReview);
            Assert.Null(match.Candidates);
        }
    }

    [Fact]
    public void LevenshteinAndSimilarityPrimitives()
    {
        Assert.Equal(3, NameResolver.LevenshteinDistance("kitten", "sitting"));
        Assert.Equal(1.0, NameResolver.Similarity("abc", "abc"));
        Assert.Equal(1.0, NameResolver.Similarity(string.Empty, string.Empty));
        Assert.Equal(0.0, NameResolver.Similarity("a", string.Empty));
    }

    private static string FixtureInput(int index)
    {
        string json = LoadFixtureJson();
        using JsonDocument fixture = JsonDocument.Parse(json);
        return fixture.RootElement.GetProperty("cases")[index].GetProperty("input").GetString() ?? string.Empty;
    }

    private static JsonObject ToJson(NameMatch match)
    {
        if (match.Candidates is not null)
        {
            JsonArray list = new();
            foreach (FuzzyCandidateMatch candidate in match.Candidates)
            {
                JsonObject row = new()
                {
                    ["candidateId"] = ToIdNode(candidate.CandidateId),
                    ["confidence"] = JsonValue.Create(candidate.Confidence),
                    ["name"] = JsonValue.Create(candidate.Name),
                };
                list.Add(row);
            }

            return new JsonObject
            {
                ["candidates"] = list,
                ["matchType"] = JsonValue.Create(match.MatchType),
                ["needsReview"] = JsonValue.Create(match.NeedsReview),
            };
        }

        JsonObject verdict = new()
        {
            ["candidateId"] = ToIdNode(match.CandidateId),
            ["confidence"] = JsonValue.Create(match.Confidence),
            ["matchType"] = JsonValue.Create(match.MatchType),
        };
        if (match.NormalizedName is not null)
        {
            verdict["normalizedName"] = JsonValue.Create(match.NormalizedName);
        }

        if (match.NeedsReview)
        {
            verdict["needsReview"] = JsonValue.Create(true);
        }

        return verdict;
    }

    private static JsonValue? ToIdNode(int? id)
    {
        return id.HasValue ? JsonValue.Create(id.Value) : null;
    }

    private static string LoadFixtureJson()
    {
        if (!File.Exists(FixturePath))
        {
            throw new InvalidOperationException("Run dotnet/tools/GoldenGen (npm run gen) to emit fixtures.");
        }

        return File.ReadAllText(FixturePath);
    }

    private static string ToCompactJson(JsonElement element)
    {
        JsonNode? node = JsonSerializer.Deserialize<JsonNode>(element.GetRawText(), CompactJson);
        return ToCompactJson(node);
    }

    private static string ToCompactJson(JsonNode? node)
    {
        return JsonSerializer.Serialize(node, CompactJson);
    }
}
