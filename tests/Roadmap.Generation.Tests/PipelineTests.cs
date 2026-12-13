using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Roadmap.Generation.Models;
using Roadmap.Generation.Pipeline;

namespace Roadmap.Generation.Tests;

public class PipelineTests
{
    private static RoadmapGenerator CreateFakeGenerator()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Agent:Provider"] = "Fake" })
            .Build();

        return new ServiceCollection()
            .AddLogging()
            .AddRoadmapGeneration(config)
            .BuildServiceProvider()
            .GetRequiredService<RoadmapGenerator>();
    }

    [Fact]
    public async Task Fake_pipeline_builds_valid_personalized_roadmap()
    {
        var generator = CreateFakeGenerator();
        var profile = new UserProfile
        {
            Goal = "Data Engineer",
            Skills = [new SkillLevel("Git", 3), new SkillLevel("Python", 1)],
        };

        var messages = new List<string>();
        var result = await generator.GenerateAsync(profile, new SyncProgress(messages.Add));

        var roadmap = result.Roadmap;
        Assert.Equal("Data Engineer", roadmap.Goal);
        Assert.Empty(RoadmapValidator.Validate(new RoadmapDraft { Summary = roadmap.Summary, Nodes = roadmap.Nodes }));
        Assert.Equal(NodeStatus.Known, roadmap.Nodes.Single(n => n.Id == "git").Status);
        Assert.Equal(NodeStatus.Refresh, roadmap.Nodes.Single(n => n.Id == "python-basics").Status);
        Assert.Equal(0, roadmap.Nodes.Single(n => n.Id == "git").EstimatedHours);
        Assert.NotEmpty(messages);
    }

    [Fact]
    public async Task Missed_deadline_is_reported_by_code_not_by_the_model()
    {
        var generator = CreateFakeGenerator();

        var tight = await generator.GenerateAsync(new UserProfile { Goal = "Data Engineer", HoursPerWeek = 1, DeadlineWeeks = 1 });
        var relaxed = await generator.GenerateAsync(new UserProfile { Goal = "Data Engineer", HoursPerWeek = 40, DeadlineWeeks = 100 });

        Assert.Contains(tight.Warnings, w => w.Contains("the deadline allows 1 h"));
        Assert.DoesNotContain(relaxed.Warnings, w => w.Contains("deadline"));
    }

    [Fact]
    public async Task Research_is_cached_by_goal()
    {
        var generator = CreateFakeGenerator();
        var first = await generator.GenerateAsync(new UserProfile { Goal = "Data Engineer" });
        var second = await generator.GenerateAsync(new UserProfile { Goal = "  data engineer " });

        // The second time there was no research — it came from the cache.
        Assert.Equal(first.Roadmap.Sources, second.Roadmap.Sources);
    }

    [Fact]
    public void Roadmap_serializes_in_snake_case()
    {
        var node = new RoadmapNode
        {
            Id = "a", Title = "A", Description = "d", Status = NodeStatus.Refresh, EstimatedHours = 3,
        };
        var json = System.Text.Json.JsonSerializer.Serialize(node, RoadmapJson.Options);
        Assert.Contains("\"estimated_hours\": 3", json);
        Assert.Contains("\"status\": \"refresh\"", json);
    }

    [Fact]
    public async Task Straight_line_gets_one_fix_attempt_and_the_branched_answer_is_used()
    {
        var builder = new ScriptedBuilder(RoadmapValidatorTests.Chain(12), RoadmapValidatorTests.Branched());

        var result = await CreateGenerator(builder).GenerateAsync(new UserProfile { Goal = "Data Engineer" });

        Assert.Equal(2, builder.Requests.Count);
        Assert.Contains(builder.Requests[1].Problems!, p => p.Contains("straight line"));
        Assert.Equal(10, result.Roadmap.Nodes.Count);
        Assert.DoesNotContain(result.Warnings, w => w.Contains("branches"));
    }

    [Fact]
    public async Task Line_that_stays_a_line_is_returned_with_a_warning()
    {
        var builder = new ScriptedBuilder(RoadmapValidatorTests.Chain(12), RoadmapValidatorTests.Chain(11));

        var result = await CreateGenerator(builder).GenerateAsync(new UserProfile { Goal = "Data Engineer" });

        Assert.Equal(11, result.Roadmap.Nodes.Count);
        Assert.Contains(result.Warnings, w => w.Contains("few branches"));
    }

    [Fact]
    public async Task Broken_shape_fix_keeps_the_valid_first_answer()
    {
        var broken = RoadmapValidatorTests.Branched() with { Summary = "" };
        var builder = new ScriptedBuilder(RoadmapValidatorTests.Chain(12), broken);

        var result = await CreateGenerator(builder).GenerateAsync(new UserProfile { Goal = "Data Engineer" });

        Assert.Equal(12, result.Roadmap.Nodes.Count);
        Assert.Contains(result.Warnings, w => w.Contains("few branches"));
    }

    [Fact]
    public async Task Shape_fix_that_runs_out_of_time_keeps_the_valid_first_tree()
    {
        // 16 s deadline − 15 s link-check reserve = 1 s for the shape fix; the hung fix is stopped after it.
        var builder = new ScriptedBuilder(RoadmapValidatorTests.Chain(12), null);

        var result = await CreateGenerator(builder, timeoutSeconds: 16)
            .GenerateAsync(new UserProfile { Goal = "Data Engineer" });

        Assert.Equal(2, builder.Requests.Count);
        Assert.Equal(12, result.Roadmap.Nodes.Count);
        Assert.Contains(result.Warnings, w => w.Contains("few branches"));
    }

    [Fact]
    public async Task Shape_fix_is_skipped_when_only_the_link_check_reserve_is_left()
    {
        var builder = new ScriptedBuilder(RoadmapValidatorTests.Chain(12), RoadmapValidatorTests.Branched());

        var result = await CreateGenerator(builder, timeoutSeconds: 15)
            .GenerateAsync(new UserProfile { Goal = "Data Engineer" });

        Assert.Single(builder.Requests);
        Assert.Equal(12, result.Roadmap.Nodes.Count);
    }

    [Fact]
    public async Task Failed_shape_fix_keeps_the_valid_first_tree()
    {
        var builder = new ScriptedBuilder(RoadmapValidatorTests.Chain(12), null)
        {
            FailWith = new RoadmapGenerationException("The free model is overloaded right now.", isTransient: true),
        };

        var result = await CreateGenerator(builder).GenerateAsync(new UserProfile { Goal = "Data Engineer" });

        Assert.Equal(12, result.Roadmap.Nodes.Count);
    }

    [Fact]
    public async Task Caller_cancel_during_the_shape_fix_is_passed_through()
    {
        var builder = new ScriptedBuilder(RoadmapValidatorTests.Chain(12), null);
        using var cts = new CancellationTokenSource();
        builder.OnHang = cts.Cancel;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateGenerator(builder).GenerateAsync(new UserProfile { Goal = "Data Engineer" }, ct: cts.Token));
    }

    private static RoadmapGenerator CreateGenerator(IRoadmapBuilder builder, int? timeoutSeconds = null)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Agent:Provider"] = "Fake",
                ["Agent:CheckLinks"] = "false",
                ["Agent:GenerationTimeoutSeconds"] = timeoutSeconds?.ToString(),
            })
            .Build();

        return new ServiceCollection()
            .AddLogging()
            .AddRoadmapGeneration(config)
            .AddSingleton(builder)
            .BuildServiceProvider()
            .GetRequiredService<RoadmapGenerator>();
    }

    /// <summary>
    /// Returns the given drafts in order and records the requests. A null draft means the model hangs
    /// (until the token is cancelled), or fails with <see cref="FailWith"/> when it is set.
    /// </summary>
    private sealed class ScriptedBuilder(params RoadmapDraft?[] drafts) : IRoadmapBuilder
    {
        public List<BuildRequest> Requests { get; } = [];

        public Exception? FailWith { get; init; }

        public Action? OnHang { get; set; }

        public async Task<BuildResult> BuildAsync(BuildRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            if (drafts[Requests.Count - 1] is { } draft)
            {
                return new BuildResult(draft, UsageReport.Empty);
            }

            if (FailWith is not null)
            {
                throw FailWith;
            }

            OnHang?.Invoke();
            await Task.Delay(Timeout.Infinite, ct);
            throw new UnreachableException();
        }
    }

    [Fact]
    public async Task Deadline_turns_a_hung_model_into_a_user_facing_error()
    {
        // InstantDelays fires the 180 s deadline at once, so the test does not wait.
        var generator = CreateGeneratorWithHungBuilder(new InstantDelays());

        var e = await Assert.ThrowsAsync<RoadmapGenerationException>(() =>
            generator.GenerateAsync(new UserProfile { Goal = "Data Engineer" }));

        Assert.Contains("took too long", e.Message);
        Assert.True(e.IsTransient);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_reported_as_a_deadline()
    {
        var generator = CreateGeneratorWithHungBuilder(TimeProvider.System);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            generator.GenerateAsync(new UserProfile { Goal = "Data Engineer" }, ct: cts.Token));
    }

    private static RoadmapGenerator CreateGeneratorWithHungBuilder(TimeProvider time)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Agent:Provider"] = "Fake" })
            .Build();

        return new ServiceCollection()
            .AddLogging()
            .AddRoadmapGeneration(config)
            .AddSingleton<IRoadmapBuilder, HungBuilder>()
            .AddSingleton(time)
            .BuildServiceProvider()
            .GetRequiredService<RoadmapGenerator>();
    }

    /// <summary>A model that accepts the request and never answers.</summary>
    private sealed class HungBuilder : IRoadmapBuilder
    {
        public async Task<BuildResult> BuildAsync(BuildRequest request, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new UnreachableException();
        }
    }

    private sealed class SyncProgress(Action<string> onReport) : IProgress<string>
    {
        public void Report(string value) => onReport(value);
    }
}
