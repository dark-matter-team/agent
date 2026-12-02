using System.Reflection;

namespace Roadmap.Agent.Claude;

/// <summary>
/// Reads the prompt and schema files from Claude/Resources. They are embedded into the assembly
/// (see Roadmap.Agent.csproj), so the API, the CLI, the tests and the Docker image need no extra files
/// next to the binaries, and a missing file fails at startup instead of in the middle of a generation.
/// </summary>
internal static class PromptResources
{
    private const string Prefix = "Roadmap.Agent.Resources.";

    public static string Load(string fileName)
    {
        var assembly = typeof(PromptResources).Assembly;
        using var stream = assembly.GetManifestResourceStream(Prefix + fileName)
            ?? throw new InvalidOperationException(
                $"Embedded resource '{Prefix + fileName}' not found. Is the file in Claude/Resources?");
        using var reader = new StreamReader(stream);

        // Same text on every OS: a Windows checkout may turn \n into \r\n.
        return reader.ReadToEnd().Replace("\r\n", "\n").TrimEnd();
    }
}
