using Roadmap.Generation.Models;
using Roadmap.Generation.Pipeline;

namespace Roadmap.Generation.Tests;

public class RoadmapValidatorTests
{
    private static RoadmapNode Node(string id, params string[] pre) => new()
    {
        Id = id,
        Title = id,
        Description = "d",
        Status = NodeStatus.Todo,
        Prerequisites = pre,
        EstimatedHours = 5,
        Steps = ["step"],
    };

    private static RoadmapDraft Draft(params RoadmapNode[] nodes) => new() { Summary = "s", Nodes = nodes };

    [Fact]
    public void Valid_graph_has_no_problems()
    {
        var draft = Draft(Node("a"), Node("b", "a"), Node("c", "a", "b"));
        Assert.Empty(RoadmapValidator.Validate(draft));
    }

    [Fact]
    public void Detects_cycle()
    {
        var draft = Draft(Node("a", "c"), Node("b", "a"), Node("c", "b"));
        Assert.Contains(RoadmapValidator.Validate(draft), p => p.Contains("cycle"));
    }

    [Fact]
    public void Detects_missing_prerequisite_and_self_reference()
    {
        var draft = Draft(Node("a", "a"), Node("b", "ghost"), Node("c"));
        var problems = RoadmapValidator.Validate(draft);
        Assert.Contains(problems, p => p.Contains("depends on itself"));
        Assert.Contains(problems, p => p.Contains("ghost"));
    }

    [Fact]
    public void Detects_duplicate_and_bad_ids()
    {
        var draft = Draft(Node("a"), Node("a"), Node("Bad Id"));
        var problems = RoadmapValidator.Validate(draft);
        Assert.Contains(problems, p => p.Contains("duplicated"));
        Assert.Contains(problems, p => p.Contains("kebab-case"));
    }

    [Fact]
    public void Detects_missing_steps_and_too_long_texts()
    {
        var noSteps = Node("a") with { Steps = [] };
        var longTitle = Node("b") with { Title = new string('x', new ValidationOptions().MaxTextLength + 1) };
        var longStep = Node("c") with { Steps = [new string('x', new ValidationOptions().MaxTextLength + 1)] };

        var problems = RoadmapValidator.Validate(Draft(noSteps, longTitle, longStep));

        Assert.Contains(problems, p => p.Contains("\"a\" has 0 steps"));
        Assert.Contains(problems, p => p.Contains("\"b\" has a title longer"));
        Assert.Contains(problems, p => p.Contains("\"c\" has an empty step or a step longer"));
    }

    [Fact]
    public void Detects_bad_resource_url()
    {
        var node = Node("a") with
        {
            Resources = [new LearningResource { Title = "x", Url = "javascript:alert(1)", Type = "docs" }],
        };
        Assert.Contains(RoadmapValidator.Validate(Draft(node, Node("b"), Node("c"))), p => p.Contains("invalid link"));
    }

    /// <summary>n nodes, each depending on the previous one.</summary>
    internal static RoadmapDraft Chain(int n) =>
        Draft([.. Enumerable.Range(0, n).Select(i => i == 0 ? Node("n0") : Node($"n{i}", $"n{i - 1}"))]);

    /// <summary>A root with three branches of three nodes each: 10 nodes, depth 4.</summary>
    internal static RoadmapDraft Branched() => Draft(
    [
        Node("root"),
        .. new[] { "a", "b", "c" }.SelectMany(b => new[]
        {
            Node($"{b}1", "root"), Node($"{b}2", $"{b}1"), Node($"{b}3", $"{b}2"),
        }),
    ]);

    [Fact]
    public void Straight_chain_is_a_shape_problem_but_not_an_error()
    {
        var chain = Chain(12);

        Assert.Empty(RoadmapValidator.Validate(chain));
        Assert.Contains(RoadmapValidator.FindShapeProblems(chain), p => p.Contains("12 of 12"));
    }

    [Fact]
    public void Branched_tree_has_no_shape_problems()
    {
        var tree = Branched();

        Assert.Empty(RoadmapValidator.Validate(tree));
        Assert.Equal(4, RoadmapValidator.Depth(tree.Nodes));
        Assert.Empty(RoadmapValidator.FindShapeProblems(tree));
    }

    [Fact]
    public void Small_roadmaps_are_not_shape_checked()
    {
        Assert.Empty(RoadmapValidator.FindShapeProblems(Chain(new ValidationOptions().MinNodesForShapeCheck - 1)));
    }

    [Fact]
    public void Depth_follows_the_deepest_prerequisite()
    {
        // "d" has two prerequisites; the deeper one ("c", depth 3) counts.
        var draft = Draft(Node("a"), Node("b", "a"), Node("c", "b"), Node("d", "a", "c"));
        Assert.Equal(4, RoadmapValidator.Depth(draft.Nodes));
    }

    [Fact]
    public void Limits_come_from_options()
    {
        var draft = Draft(Node("a"), Node("b", "a"), Node("c", "a"), Node("d", "a"));
        var tight = new ValidationOptions { MaxNodes = 3, MaxTextLength = 1 };

        var problems = RoadmapValidator.Validate(draft, tight);

        Assert.Contains(problems, p => p.Contains("4 nodes, expected 3 to 3"));
        Assert.Empty(RoadmapValidator.Validate(draft));
    }

    [Fact]
    public void Shape_check_threshold_comes_from_options()
    {
        var chain = Chain(5);
        Assert.Empty(RoadmapValidator.FindShapeProblems(chain));
        Assert.NotEmpty(RoadmapValidator.FindShapeProblems(chain, new ValidationOptions { MinNodesForShapeCheck = 5 }));
    }

    [Fact]
    public void Defaults_match_the_previous_constants()
    {
        var o = new ValidationOptions();
        Assert.Equal((3, 50, 200, 8, 500, 8, 0.6),
            (o.MinNodes, o.MaxNodes, o.MaxTextLength, o.MaxSteps, o.MaxEstimatedHours, o.MinNodesForShapeCheck, o.MaxDepthShare));
        Assert.Empty(o.FindConfigErrors());
        Assert.Equal(16000, new ClaudeOptions().MaxTokens);
    }

    [Fact]
    public void Bad_limits_are_config_errors()
    {
        Assert.NotEmpty(new ValidationOptions { MinNodes = 10, MaxNodes = 5 }.FindConfigErrors());
        Assert.NotEmpty(new ValidationOptions { MaxDepthShare = 0 }.FindConfigErrors());
    }
}
