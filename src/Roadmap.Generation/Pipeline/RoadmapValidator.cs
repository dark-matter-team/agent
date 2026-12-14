using System.Text.RegularExpressions;
using Roadmap.Generation.Models;

namespace Roadmap.Generation.Pipeline;

/// <summary>
/// Checks the graph in code. The model can make mistakes — this is where we catch them.
/// Messages are written so they can be sent back to the model to fix.
/// The limits come from <see cref="ValidationOptions"/> (the "Agent:Validation" config section).
/// </summary>
public static partial class RoadmapValidator
{
    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex IdPattern();

    public static IReadOnlyList<string> Validate(RoadmapDraft draft, ValidationOptions? limits = null)
    {
        var l = limits ?? ValidationOptions.Defaults;
        var problems = new List<string>();
        var nodes = draft.Nodes;

        if (string.IsNullOrWhiteSpace(draft.Summary))
        {
            problems.Add("The summary field is empty.");
        }

        if (nodes.Count < l.MinNodes || nodes.Count > l.MaxNodes)
        {
            problems.Add($"There are {nodes.Count} nodes, expected {l.MinNodes} to {l.MaxNodes}.");
        }

        var ids = new HashSet<string>();
        foreach (var node in nodes)
        {
            if (!IdPattern().IsMatch(node.Id))
            {
                problems.Add($"id \"{node.Id}\" must be lowercase kebab-case.");
            }

            if (!ids.Add(node.Id))
            {
                problems.Add($"id \"{node.Id}\" is duplicated.");
            }

            if (string.IsNullOrWhiteSpace(node.Title))
            {
                problems.Add($"Node \"{node.Id}\" has an empty title.");
            }
            else if (node.Title.Length > l.MaxTextLength)
            {
                problems.Add($"Node \"{node.Id}\" has a title longer than {l.MaxTextLength} characters.");
            }

            if (node.Steps.Count < 1 || node.Steps.Count > l.MaxSteps)
            {
                problems.Add($"Node \"{node.Id}\" has {node.Steps.Count} steps, expected 1 to {l.MaxSteps}.");
            }
            else if (node.Steps.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > l.MaxTextLength))
            {
                problems.Add($"Node \"{node.Id}\" has an empty step or a step longer than {l.MaxTextLength} characters.");
            }

            if (node.EstimatedHours < 0 || node.EstimatedHours > l.MaxEstimatedHours)
            {
                problems.Add($"Node \"{node.Id}\" has an unrealistic estimated_hours = {node.EstimatedHours}.");
            }

            foreach (var r in node.Resources)
            {
                if (!Uri.TryCreate(r.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                {
                    problems.Add($"Node \"{node.Id}\" has an invalid link \"{r.Url}\".");
                }
            }
        }

        foreach (var node in nodes)
        {
            foreach (var pre in node.Prerequisites)
            {
                if (pre == node.Id)
                {
                    problems.Add($"Node \"{node.Id}\" depends on itself.");
                }
                else if (!ids.Contains(pre))
                {
                    problems.Add($"Node \"{node.Id}\" references a non-existent node \"{pre}\".");
                }
            }
        }

        var cycle = FindCycle(nodes);
        if (cycle is not null)
        {
            problems.Add($"The graph has a cycle: {string.Join(" → ", cycle)}.");
        }

        return problems;
    }

    /// <summary>
    /// Soft check of the tree's shape, run only on a graph that passed <see cref="Validate"/>.
    /// A near-straight chain is still a valid roadmap, so this never fails a generation:
    /// the generator asks the model once to fix it and otherwise returns it with a warning.
    /// </summary>
    public static IReadOnlyList<string> FindShapeProblems(RoadmapDraft draft, ValidationOptions? limits = null)
    {
        var l = limits ?? ValidationOptions.Defaults;
        var nodes = draft.Nodes;
        if (nodes.Count < l.MinNodesForShapeCheck)
        {
            return [];
        }

        var depth = Depth(nodes);
        var maxDepth = (int)Math.Floor(nodes.Count * l.MaxDepthShare);
        if (depth <= maxDepth)
        {
            return [];
        }

        return
        [
            $"The tree is almost a straight line: its longest chain has {depth} of {nodes.Count} nodes " +
            $"(at most {maxDepth} expected). Topics that do not depend on each other must share the same parent " +
            "instead of following one another: make 2–4 branches.",
        ];
    }

    /// <summary>
    /// Number of nodes on the longest prerequisite chain. With several prerequisites the deepest one counts,
    /// like the backend, which keeps the deepest prerequisite as the parent. Expects a graph without cycles.
    /// </summary>
    public static int Depth(IReadOnlyList<RoadmapNode> nodes)
    {
        var byId = nodes.GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First());
        var memo = new Dictionary<string, int>();

        int DepthOf(string id)
        {
            if (memo.TryGetValue(id, out var known))
            {
                return known;
            }

            // Plain loops instead of LINQ: this runs for every node, and Where/Select/DefaultIfEmpty
            // would allocate iterators and a delegate on every call.
            var deepestParent = 0;
            foreach (var p in byId[id].Prerequisites)
            {
                if (p != id && byId.ContainsKey(p))
                {
                    deepestParent = Math.Max(deepestParent, DepthOf(p));
                }
            }

            var d = 1 + deepestParent;
            memo[id] = d;
            return d;
        }

        var max = 0;
        foreach (var id in byId.Keys)
        {
            max = Math.Max(max, DepthOf(id));
        }

        return max;
    }

    /// <summary>Depth-first search for a cycle. Returns the nodes of the cycle or null.</summary>
    private static List<string>? FindCycle(IReadOnlyList<RoadmapNode> nodes)
    {
        var edges = nodes
            .GroupBy(n => n.Id)
            .ToDictionary(g => g.Key, g => g.First().Prerequisites.Where(p => p != g.Key).ToList());

        var state = new Dictionary<string, int>(); // 0 — not visited, 1 — on the stack, 2 — done
        var stack = new List<string>();

        List<string>? Visit(string id)
        {
            state[id] = 1;
            stack.Add(id);
            foreach (var next in edges.GetValueOrDefault(id, []))
            {
                if (!edges.ContainsKey(next))
                {
                    continue; // non-existent node — already reported above
                }

                var s = state.GetValueOrDefault(next);
                if (s == 1)
                {
                    var start = stack.IndexOf(next);
                    return [.. stack[start..], next];
                }

                if (s == 0 && Visit(next) is { } found)
                {
                    return found;
                }
            }

            stack.RemoveAt(stack.Count - 1);
            state[id] = 2;
            return null;
        }

        foreach (var id in edges.Keys)
        {
            if (state.GetValueOrDefault(id) == 0 && Visit(id) is { } cycle)
            {
                return cycle;
            }
        }

        return null;
    }
}
