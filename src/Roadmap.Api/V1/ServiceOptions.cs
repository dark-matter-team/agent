using System.ComponentModel.DataAnnotations;

namespace Roadmap.Api.V1;

/// <summary>The "Service" section: settings of the AI generation service API (not of the generator).</summary>
public sealed class ServiceOptions
{
    public const string SectionName = "Service";

    /// <summary>
    /// Shared key the backend sends in X-Api-Key. Locally any value (the same on both sides);
    /// on Azure a long random value from the container app secrets (Service__ApiKey). Never in Git.
    /// </summary>
    [Required(AllowEmptyStrings = false)]
    public string ApiKey { get; set; } = "";

    /// <summary>
    /// Generations running at the same time. The backend sends at most 2 (Ai:MaxConcurrentRequests);
    /// anything above that gets 429, so a misconfigured client cannot burn the model quota.
    /// </summary>
    [Range(1, 20)]
    public int MaxConcurrentGenerations { get; set; } = 2;

    /// <summary>Retry-After sent with that 429.</summary>
    [Range(1, 300)]
    public int BusyRetryAfterSeconds { get; set; } = 10;
}
