namespace Roadmap.Generation.Claude;

/// <summary>
/// Reads the prompt and schema files from Claude/Resources.
/// - Prompts (*.md) are plain files copied next to the app into Prompts/ (see Roadmap.Generation.csproj),
///   so they can be changed without a rebuild: edit the file and restart. Set the PROMPTS_DIR
///   environment variable to read them from another folder, e.g. a volume mounted into the container.
/// - The JSON Schema is embedded into the assembly: the code parses and validates exactly that shape,
///   so changing it at runtime without the code would only break generation.
/// </summary>
internal static class PromptResources
{
    public const string DirectoryVariable = "PROMPTS_DIR";

    private const string EmbeddedPrefix = "Roadmap.Generation.Resources.";

    public static string Directory =>
        Environment.GetEnvironmentVariable(DirectoryVariable) is { Length: > 0 } custom
            ? custom
            : Path.Combine(AppContext.BaseDirectory, "Prompts");

    /// <summary>A prompt file from Prompts/ (or PROMPTS_DIR).</summary>
    public static string Load(string fileName)
    {
        var path = Path.Combine(Directory, fileName);
        if (!File.Exists(path))
        {
            throw new InvalidOperationException(
                $"Prompt file '{path}' not found. Copy it from src/Roadmap.Generation/Claude/Resources or fix {DirectoryVariable}.");
        }

        return Normalize(File.ReadAllText(path));
    }

    /// <summary>A file embedded into the assembly (the JSON Schema).</summary>
    public static string LoadEmbedded(string fileName)
    {
        using var stream = typeof(PromptResources).Assembly.GetManifestResourceStream(EmbeddedPrefix + fileName)
            ?? throw new InvalidOperationException($"Embedded resource '{EmbeddedPrefix + fileName}' not found.");
        using var reader = new StreamReader(stream);
        return Normalize(reader.ReadToEnd());
    }

    // Same text on every OS: a Windows checkout may turn \n into \r\n.
    private static string Normalize(string text) => text.Replace("\r\n", "\n").TrimEnd();
}
