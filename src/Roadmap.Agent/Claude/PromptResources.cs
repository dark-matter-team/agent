namespace Roadmap.Agent.Claude;

/// <summary>
/// Reads the prompt and schema files. They are plain files copied next to the app into Prompts/
/// (see Roadmap.Agent.csproj), so they can be changed without a rebuild: edit the file and restart.
/// Set the PROMPTS_DIR environment variable to read them from another folder,
/// e.g. a volume mounted into the container.
/// </summary>
internal static class PromptResources
{
    public const string DirectoryVariable = "PROMPTS_DIR";

    public static string Directory =>
        Environment.GetEnvironmentVariable(DirectoryVariable) is { Length: > 0 } custom
            ? custom
            : Path.Combine(AppContext.BaseDirectory, "Prompts");

    public static string Load(string fileName)
    {
        var path = Path.Combine(Directory, fileName);
        if (!File.Exists(path))
        {
            throw new InvalidOperationException(
                $"Prompt file '{path}' not found. Copy it from src/Roadmap.Agent/Claude/Resources or fix {DirectoryVariable}.");
        }

        // Same text on every OS: a Windows checkout may turn \n into \r\n.
        return File.ReadAllText(path).Replace("\r\n", "\n").TrimEnd();
    }
}
