using Roadmap.Generation.Models;
using Roadmap.Generation.Pipeline;

namespace Roadmap.Api.V1;

/// <summary>Request of POST /v1/generate (ai-service-contract.md). snake_case on the wire.</summary>
public sealed record GenerateRequest
{
    public string? Goal { get; init; }
    public string? KnowledgeLevel { get; init; }
    public int HoursPerWeek { get; init; }
    public string? Language { get; init; }
    public bool FreeResourcesOnly { get; init; }
}

public sealed record GenerateResponse(
    string Summary,
    IReadOnlyList<string> Tags,
    IReadOnlyList<RoadmapNode> Nodes,
    GenerateUsage Usage,
    string? Model,
    IReadOnlyList<string> Warnings)
{
    public static GenerateResponse From(GenerationResult result) => new(
        result.Roadmap.Summary,
        result.Roadmap.Tags,
        result.Roadmap.Nodes,
        // Cache reads are input tokens too: the backend's token limits count everything sent to the model.
        new GenerateUsage(
            result.Usage.InputTokens + result.Usage.CacheReadTokens,
            result.Usage.OutputTokens,
            result.Usage.WebSearches),
        result.Model,
        result.Warnings);
}

public sealed record GenerateUsage(long InputTokens, long OutputTokens, long WebSearches);
