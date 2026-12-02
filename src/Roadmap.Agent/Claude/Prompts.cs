using System.Text;
using System.Text.Json;
using Roadmap.Agent.Models;
using Roadmap.Agent.Pipeline;

namespace Roadmap.Agent.Claude;

/// <summary>
/// All prompts in one place. The fixed system prompts are plain files in Claude/Resources
/// (research-system.md, build-system.md), copied next to the app into Prompts/:
/// edit them there and restart, no rebuild needed (see PromptResources). The user messages are
/// assembled here from the profile and the research results.
/// After every change, run the sample profiles (samples/profiles) and compare the results.
/// </summary>
public static class Prompts
{
    // ---------- Step 1: research ----------

    public static readonly string ResearchSystem = PromptResources.Load("research-system.md");

    public static string ResearchUser(ResearchRequest request, DateOnly today) => $"""
        User's goal: {request.Goal}
        Today's date: {today:yyyy-MM-dd}
        Preferred materials language: {SupportedLanguages.NameOf(request.Language)}
        Free materials only: {(request.FreeResourcesOnly ? "yes" : "no, paid is fine too")}

        Gather information following the instructions.
        """;

    // ---------- Step 2: building the roadmap ----------

    public static readonly string BuildSystem = PromptResources.Load("build-system.md");

    /// <summary>
    /// For models that cannot enforce a JSON Schema themselves: the schema goes into the prompt,
    /// and RoadmapValidator checks the result.
    /// </summary>
    public static string JsonOnly(string schemaJson) => $"""
        Respond with ONLY one JSON object — no markdown, no code fences, no text before or after it.
        The object must match this JSON Schema exactly:
        {schemaJson}
        """;

    public static string BuildUser(BuildRequest request)
    {
        var sb = new StringBuilder();

        sb.AppendLine("## Output language");
        sb.AppendLine(SupportedLanguages.NameOf(request.Profile.Language));
        sb.AppendLine();

        sb.AppendLine("## Learner profile");
        sb.AppendLine(JsonSerializer.Serialize(request.Profile, RoadmapJson.Options));
        sb.AppendLine();

        sb.AppendLine("## Research results");
        sb.AppendLine(request.Research.Notes);
        sb.AppendLine();

        sb.AppendLine("## Sources found by the search (link one to a node only if the page is about that node's topic)");
        foreach (var s in request.Research.Sources)
        {
            sb.AppendLine($"- {s.Title}: {s.Url}");
        }

        if (request.PreviousAttempt is not null && request.Problems is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("## Your previous attempt failed validation");
            sb.AppendLine(JsonSerializer.Serialize(request.PreviousAttempt, RoadmapJson.Options));
            sb.AppendLine();
            sb.AppendLine("Problems to fix:");
            foreach (var p in request.Problems)
            {
                sb.AppendLine($"- {p}");
            }
            sb.AppendLine();
            sb.AppendLine("Return the full corrected roadmap.");
        }
        else
        {
            sb.AppendLine();
            sb.AppendLine("Build the roadmap following the rules.");
        }

        return sb.ToString();
    }
}
