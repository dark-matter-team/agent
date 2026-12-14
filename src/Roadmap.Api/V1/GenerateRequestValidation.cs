using Roadmap.Generation.Models;

namespace Roadmap.Api.V1;

/// <summary>Checks the request against the contract and turns it into the generator's profile.</summary>
public static class GenerateRequestValidation
{
    public const int MaxGoalLength = 500;
    public const int MaxHoursPerWeek = 80;

    public static readonly IReadOnlySet<string> KnowledgeLevels =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "beginner", "intermediate", "advanced" };

    /// <summary>Returns null when the request is valid, otherwise the first problem.</summary>
    public static string? Validate(GenerateRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.Goal) || r.Goal.Trim().Length > MaxGoalLength)
        {
            return $"goal: 1 to {MaxGoalLength} characters.";
        }

        if (r.KnowledgeLevel is null || !KnowledgeLevels.Contains(r.KnowledgeLevel))
        {
            return "knowledge_level: one of beginner, intermediate, advanced.";
        }

        if (r.HoursPerWeek is < 1 or > MaxHoursPerWeek)
        {
            return $"hours_per_week: 1 to {MaxHoursPerWeek}.";
        }

        if (r.Language is null || !SupportedLanguages.IsSupported(r.Language))
        {
            return $"language: one of {string.Join(", ", SupportedLanguages.Names.Keys)}.";
        }

        return null;
    }

    public static UserProfile ToProfile(GenerateRequest r) => new()
    {
        Goal = r.Goal!.Trim(),
        // Same wording the backend used in-process, so both modes produce the same prompts.
        Background = $"Self-assessed overall level for this goal: {r.KnowledgeLevel!.ToLowerInvariant()}.",
        HoursPerWeek = r.HoursPerWeek,
        Language = r.Language!,
        FreeResourcesOnly = r.FreeResourcesOnly,
    };
}
