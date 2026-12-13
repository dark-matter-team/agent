using System.Text.Json;

namespace Roadmap.Generation.Claude;

/// <summary>
/// JSON Schema of the build step response (Claude/Resources/roadmap-schema.json, embedded into the assembly). Structured outputs guarantee
/// that the model returns JSON of exactly this shape.
/// Limitations: every object needs additionalProperties = false,
/// minimum/maxLength etc. are not supported (RoadmapValidator checks those).
/// </summary>
public static class RoadmapSchema
{
    public static readonly string Json = PromptResources.LoadEmbedded("roadmap-schema.json");

    /// <summary>
    /// The same schema without "format" keywords: some OpenAI-compatible providers reject them.
    /// URLs are checked by RoadmapValidator anyway.
    /// </summary>
    public static readonly string PortableJson = Json.Replace(", \"format\": \"uri\"", "");

    public static Dictionary<string, JsonElement> AsDictionary() =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Json)!;
}
