using System.Text.Json;
using Microsoft.Extensions.Options;
using Roadmap.Generation;
using Roadmap.Generation.Pipeline;

namespace Roadmap.Api.V1;

/// <summary>
/// POST /v1/generate: one request, one roadmap draft (ai-service-contract.md).
/// The backend's worker waits for the answer; the service keeps no jobs and no database.
/// </summary>
public static class GenerateEndpoint
{
    public const string RequestIdHeader = "X-Request-Id";

    public static IEndpointRouteBuilder MapGenerateEndpoint(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/generate", GenerateAsync)
            .Accepts<GenerateRequest>("application/json")
            .Produces<GenerateResponse>()
            .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status429TooManyRequests)
            .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);
        return app;
    }

    private static async Task<IResult> GenerateAsync(
        HttpContext http,
        RoadmapGenerator generator,
        GenerationSlots slots,
        IOptions<ServiceOptions> options,
        ILoggerFactory loggers)
    {
        var logger = loggers.CreateLogger("Roadmap.Api.V1.Generate");
        var requestId = http.Request.Headers[RequestIdHeader].ToString();
        using var scope = logger.BeginScope(new Dictionary<string, object> { ["RequestId"] = requestId });

        // The body is read here, not bound by the framework, so broken JSON also gets {"error": "..."}.
        GenerateRequest? request;
        try
        {
            request = await http.Request.ReadFromJsonAsync<GenerateRequest>(RoadmapJson.Options, http.RequestAborted);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return Error(StatusCodes.Status400BadRequest, "The body must be a JSON object (see the API contract).");
        }

        if (request is null)
        {
            return Error(StatusCodes.Status400BadRequest, "The body must be a JSON object (see the API contract).");
        }

        if (GenerateRequestValidation.Validate(request) is { } problem)
        {
            logger.LogWarning("Invalid request {RequestId}: {Problem}", requestId, problem);
            return Error(StatusCodes.Status400BadRequest, problem);
        }

        using var slot = slots.TryTake();
        if (slot is null)
        {
            http.Response.Headers.RetryAfter = options.Value.BusyRetryAfterSeconds.ToString();
            return Error(StatusCodes.Status429TooManyRequests, "The AI is busy, try again later.");
        }

        var ct = http.RequestAborted;
        try
        {
            logger.LogInformation("Generation {RequestId} started", requestId);
            var result = await generator.GenerateAsync(GenerateRequestValidation.ToProfile(request), ct: ct);
            foreach (var warning in result.Warnings)
            {
                logger.LogInformation("Generation {RequestId} warning: {Warning}", requestId, warning);
            }

            return Results.Ok(GenerateResponse.From(result));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The backend cancelled (the user pressed Cancel): nobody reads the answer, not an error.
            logger.LogInformation("Generation {RequestId} cancelled by the caller", requestId);
            return Results.Empty;
        }
        catch (RoadmapGenerationException e)
        {
            // All models failed, the draft stayed invalid after the fix retry, or the time budget ran out.
            // The service has already retried, so the contract tells the backend not to retry a 503.
            logger.LogWarning(e, "Generation {RequestId} failed", requestId);
            return Error(StatusCodes.Status503ServiceUnavailable, e.Message);
        }
        catch (HttpRequestException e)
        {
            logger.LogWarning(e, "Generation {RequestId} failed: model provider unreachable", requestId);
            return Error(StatusCodes.Status503ServiceUnavailable,
                "The AI provider is unreachable right now. Please try again in a few minutes.");
        }
    }

    private static IResult Error(int status, string message) =>
        Results.Json(new ErrorResponse(message), statusCode: status);
}

/// <summary>Counts running generations; see ServiceOptions.MaxConcurrentGenerations.</summary>
public sealed class GenerationSlots(IOptions<ServiceOptions> options)
{
    private readonly SemaphoreSlim slots = new(options.Value.MaxConcurrentGenerations);

    /// <summary>A slot to dispose when the generation ends, or null when all are taken.</summary>
    public IDisposable? TryTake() => slots.Wait(0) ? new Release(slots) : null;

    private sealed class Release(SemaphoreSlim slots) : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0)
            {
                slots.Release();
            }
        }
    }
}
