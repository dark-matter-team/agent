namespace Roadmap.Api.V1;

/// <summary>Error body of every endpoint: {"error": "..."}. The text is safe to show to the user.</summary>
public sealed record ErrorResponse(string Error);
