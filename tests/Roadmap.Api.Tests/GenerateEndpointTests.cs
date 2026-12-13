using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Roadmap.Generation.Pipeline;

namespace Roadmap.Api.Tests;

/// <summary>POST /v1/generate against the contract, with the Fake provider (no network, no keys).</summary>
public class GenerateEndpointTests
{
    private const string Key = "test-key";

    private static readonly object ValidBody = new
    {
        goal = "Become a junior backend developer",
        knowledge_level = "beginner",
        hours_per_week = 5,
        language = "en",
        free_resources_only = true,
    };

    [Fact]
    public async Task Valid_request_returns_the_draft_with_usage_and_model()
    {
        using var app = CreateApp();
        var response = await Send(app.CreateClient(), ValidBody, Key);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("summary").GetString()));
        Assert.True(root.GetProperty("nodes").GetArrayLength() >= 3);
        var node = root.GetProperty("nodes")[0];
        Assert.True(node.TryGetProperty("estimated_hours", out _));
        Assert.True(node.TryGetProperty("steps", out _));
        Assert.True(root.GetProperty("usage").TryGetProperty("input_tokens", out _));
        Assert.True(root.GetProperty("usage").TryGetProperty("web_searches", out _));
        Assert.Equal("fake", root.GetProperty("model").GetString());
        Assert.Equal(JsonValueKind.Array, root.GetProperty("warnings").ValueKind);
        Assert.False(root.TryGetProperty("sources", out _)); // not part of the contract
    }

    public static TheoryData<object> InvalidBodies => new()
    {
        new { goal = "", knowledge_level = "beginner", hours_per_week = 5, language = "en" },
        new { goal = new string('a', 501), knowledge_level = "beginner", hours_per_week = 5, language = "en" },
        new { goal = "Go", knowledge_level = "expert", hours_per_week = 5, language = "en" },
        new { goal = "Go", knowledge_level = "beginner", hours_per_week = 0, language = "en" },
        new { goal = "Go", knowledge_level = "beginner", hours_per_week = 5, language = "de" },
    };

    [Theory]
    [MemberData(nameof(InvalidBodies))]
    public async Task Invalid_request_is_400_with_an_error_text(object body)
    {
        using var app = CreateApp();
        var response = await Send(app.CreateClient(), body, Key);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("error").GetString()));
    }

    [Fact]
    public async Task Broken_json_is_400_with_an_error_text()
    {
        using var app = CreateApp();
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/generate")
        {
            Content = new StringContent("{not json", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Api-Key", Key);

        var response = await app.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("\"error\"", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Time_budget_ran_out_is_503()
    {
        // The hung model never answers; InstantDelays fires the 180 s budget at once.
        using var app = CreateApp(services => services
            .AddSingleton<IRoadmapBuilder>(new HungBuilder())
            .AddSingleton<TimeProvider>(new InstantDelays()));

        var response = await Send(app.CreateClient(), ValidBody, Key);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("took too long", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Request_above_the_concurrency_limit_is_429_with_retry_after()
    {
        var hung = new HungBuilder();
        using var app = CreateApp(
            services => services.AddSingleton<IRoadmapBuilder>(hung),
            ("Service:MaxConcurrentGenerations", "1"));
        var client = app.CreateClient();
        using var first = new CancellationTokenSource();

        var running = Send(client, ValidBody, Key, first.Token);
        await hung.Started.WaitAsync(TimeSpan.FromSeconds(10));
        var second = await Send(client, ValidBody, Key);
        await first.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);

        Assert.Equal((HttpStatusCode)429, second.StatusCode);
        Assert.NotNull(second.Headers.RetryAfter);
    }

    private static WebApplicationFactory<Program> CreateApp(
        Action<IServiceCollection>? services = null, params (string Key, string Value)[] settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting("Service:ApiKey", Key);
            b.UseSetting("Agent:Provider", "Fake");
            b.UseSetting("Agent:CheckLinks", "false");
            foreach (var (k, v) in settings)
            {
                b.UseSetting(k, v);
            }

            if (services is not null)
            {
                b.ConfigureTestServices(services);
            }
        });

    private static Task<HttpResponseMessage> Send(HttpClient client, object body, string? key, CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/generate") { Content = JsonContent.Create(body) };
        if (key is not null)
        {
            request.Headers.Add("X-Api-Key", key);
        }

        request.Headers.Add("X-Request-Id", Guid.NewGuid().ToString());
        return client.SendAsync(request, ct);
    }

    /// <summary>A model that accepts the request and never answers. One instance per test, so tests do not share <see cref="Started"/>.</summary>
    private sealed class HungBuilder : IRoadmapBuilder
    {
        private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => started.Task;

        public async Task<BuildResult> BuildAsync(BuildRequest request, CancellationToken ct)
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new UnreachableException();
        }
    }

    /// <summary>Real clock, but every timer fires at once: deadlines and backoff do not wait.</summary>
    private sealed class InstantDelays : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, dueTime == Timeout.InfiniteTimeSpan ? dueTime : TimeSpan.Zero, period);
    }
}
