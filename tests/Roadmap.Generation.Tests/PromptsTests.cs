using Roadmap.Generation.Claude;
using Roadmap.Generation.Models;
using Roadmap.Generation.Pipeline;

namespace Roadmap.Generation.Tests;

public class PromptsTests
{
    private static readonly ResearchResult Research = new(
        "notes", [new SourceLink("Docs", "https://example.com")], UsageReport.Empty, DateTimeOffset.UnixEpoch);

    [Fact]
    public void Prompts_name_the_language_instead_of_the_ambiguous_code()
    {
        var profile = new UserProfile { Goal = "Data Engineer", Language = "uk" };

        var research = Prompts.ResearchUser(new ResearchRequest(profile.Goal, profile.Language, false), new DateOnly(2026, 11, 10));
        var build = Prompts.BuildUser(new BuildRequest(profile, Research));

        Assert.Contains("Preferred materials language: Ukrainian", research);
        Assert.Contains("## Output language\nUkrainian", build.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Prompt_files_are_copied_next_to_the_app_and_the_schema_is_embedded()
    {
        Assert.StartsWith("You are a researcher", Prompts.ResearchSystem);
        Assert.StartsWith("You are an experienced mentor", Prompts.BuildSystem);
        Assert.DoesNotContain("\r", Prompts.BuildSystem);

        var schema = RoadmapSchema.AsDictionary();
        Assert.Equal("object", schema["type"].GetString());
        Assert.Contains("\"format\": \"uri\"", RoadmapSchema.Json);
        Assert.DoesNotContain("\"format\"", RoadmapSchema.PortableJson);
    }

    [Theory]
    [InlineData("en", true)]
    [InlineData("uk", true)]
    [InlineData("ru", false)]
    public void Only_english_and_ukrainian_are_supported(string code, bool supported) =>
        Assert.Equal(supported, SupportedLanguages.IsSupported(code));
}
