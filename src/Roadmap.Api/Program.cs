using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;
using Roadmap.Generation;
using Roadmap.Generation.Models;
using Roadmap.Api;
using Roadmap.Api.Jobs;
using Roadmap.Api.V1;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRoadmapGeneration(builder.Configuration);
builder.Services.AddSingleton<RoadmapJobStore>();
builder.Services.AddHostedService<RoadmapWorker>();
builder.Services.ConfigureHttpJsonOptions(o => RoadmapJson.Configure(o.SerializerOptions));
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

builder.Services.AddOptions<ServiceOptions>()
    .Bind(builder.Configuration.GetSection(ServiceOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddSingleton<GenerationSlots>();

// Every generation costs money — limit how often it can be started.
// Once there is authentication, limit per user id instead of per IP.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("generate", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(10) }));
});

var app = builder.Build();

// Unexpected errors: 500 with the contract's {"error": "..."} body, details only in the log.
app.UseExceptionHandler(errors => errors.Run(ctx =>
{
    ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
    return ctx.Response.WriteAsJsonAsync(new ErrorResponse("Unexpected error in the AI service."));
}));

if (app.Environment.IsDevelopment())
{
    // OpenAPI document of the contract: /openapi/v1.json.
    app.MapOpenApi();

    // Demo page (wwwroot/index.html) to try the generation in a browser.
    // Not served in production: the real frontend lives elsewhere.
    app.UseDefaultFiles();
    app.UseStaticFiles();

    // Which model the demo is running on (shown in the page header).
    app.MapGet("/api/info", (IOptions<GenerationOptions> o) => Results.Ok(new
    {
        provider = o.Value.Provider,
        model = o.Value.ActiveModel,
        free = !o.Value.IsPaid,
        web_search = Providers.Normalize(o.Value.Provider) switch
        {
            Providers.Claude => "Claude web search",
            Providers.OpenAICompatible => string.IsNullOrWhiteSpace(o.Value.Tavily.ApiKey) ? "none" : "Tavily",
            _ => "fake",
        },
    }));
}

app.UseRateLimiter();

// Everything under /v1 needs the shared key; /health stays open for the Azure probes.
app.UseWhen(ctx => ctx.Request.Path.StartsWithSegments("/v1"), v1 => v1.UseMiddleware<ApiKeyMiddleware>());

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

// The API the backend uses (ai-service-contract.md).
app.MapGenerateEndpoint();

// The older job API below only serves the demo page; the backend does not use it.
if (app.Environment.IsDevelopment())
{
    MapDemoJobs(app);
}

app.Run();

static void MapDemoJobs(WebApplication app)
{
    var roadmaps = app.MapGroup("/api/roadmaps");

    // Start a generation. Responds immediately (202) — fetch the roadmap with GET.
    roadmaps.MapPost("/", (UserProfile profile, RoadmapJobStore store) =>
    {
        var errors = ProfileValidation.Validate(profile);
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var job = store.Enqueue(profile);
        return job is null
            ? Results.Problem("The service is busy, please try again in a minute.", statusCode: StatusCodes.Status503ServiceUnavailable)
            : Results.Accepted($"/api/roadmaps/{job.Id}", job);
    }).RequireRateLimiting("generate");

    // Status and result. The client polls until status is done or failed.
    roadmaps.MapGet("/{id:guid}", (Guid id, RoadmapJobStore store) =>
        store.Get(id) is { } job ? Results.Ok(job) : Results.NotFound());
}

public partial class Program;
