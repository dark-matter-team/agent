using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Roadmap.Agent.Models;

namespace Roadmap.Agent.Pipeline;

/// <summary>
/// The main pipeline. It does not depend on a specific model: the steps come in through interfaces,
/// so Claude can be swapped for a stub (Fake) or another provider.
///
///   1. Research (cached per goal)
///   2. Build the graph
///   3. Validate in code → if there are errors, one attempt to fix them
///   4. Check links
/// </summary>
public sealed class RoadmapGenerator(
    IResearcher researcher,
    IRoadmapBuilder builder,
    ILinkChecker linkChecker,
    IResearchCache cache,
    IOptions<AgentOptions> options,
    TimeProvider time,
    ILogger<RoadmapGenerator> logger)
{
    public async Task<GenerationResult> GenerateAsync(
        UserProfile profile, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var warnings = new List<string>();
        var usage = UsageReport.Empty;

        // 1. Research
        var researchRequest = new ResearchRequest(profile.Goal, profile.Language, profile.FreeResourcesOnly);
        if (!cache.TryGet(researchRequest.CacheKey, out var research))
        {
            progress?.Report("Researching the current job market…");
            research = await researcher.ResearchAsync(researchRequest, ct);
            usage += research.Usage;

            // Research without sources (search not configured or failed) is not cached,
            // so the next request tries the search again.
            if (research.Sources.Count > 0)
            {
                cache.Set(researchRequest.CacheKey, research);
            }
            else
            {
                warnings.Add("Built without web search: no fresh sources were available.");
            }
        }
        else
        {
            logger.LogInformation("Research for '{Goal}' taken from cache", profile.Goal);
        }

        // 2. Build
        progress?.Report("Building your personal roadmap…");
        var build = await builder.BuildAsync(new BuildRequest(profile, research), ct);
        usage += build.Usage;

        // 3. Validate, with one attempt to fix. A straight-line tree (KNU-92) also gets that one attempt,
        //    but stays a warning: a valid line is better than no roadmap.
        //
        //    Why only one fix attempt:
        //    - This is not a retry of a failed request. The model answered, but the roadmap breaks our rules
        //      (a cycle, a missing parent, a bad link…). We send the draft back with the list of problems.
        //      Network errors, 429 and 5xx are retried separately, inside each call (KNU-38: SDK retries
        //      for Claude, own retries for OpenAI-compatible providers and Tavily).
        //    - A build call is the slowest and most expensive call in the pipeline. The whole generation has
        //      to fit the backend's timeout (180 s, KNU-38), so research + build + one fix is the budget.
        //    - If the model could not fix the problems with the exact list in front of it, another round is
        //      unlikely to do better and doubles the cost. We fail with a clear error instead, and the caller
        //      can start a new generation.
        //    If the logs show that a second attempt would often help, turn this into a setting.
        var problems = RoadmapValidator.Validate(build.Draft);
        var shapeProblems = problems.Count == 0 ? RoadmapValidator.FindShapeProblems(build.Draft) : [];
        if (problems.Count > 0 || shapeProblems.Count > 0)
        {
            logger.LogWarning("Roadmap failed validation ({Count}): {Problems}",
                problems.Count + shapeProblems.Count, problems.Concat(shapeProblems));
            progress?.Report("Fixing problems in the roadmap…");
            var original = build;
            var fixedBuild = await builder.BuildAsync(
                new BuildRequest(profile, research, build.Draft, [.. problems, .. shapeProblems]), ct);
            usage += fixedBuild.Usage;

            var fixedProblems = RoadmapValidator.Validate(fixedBuild.Draft);
            if (fixedProblems.Count == 0)
            {
                build = fixedBuild;
            }
            else if (problems.Count > 0)
            {
                throw new RoadmapGenerationException(
                    "Could not build a valid roadmap: " + string.Join(" ", fixedProblems.Take(3)), isTransient: true);
            }
            else
            {
                // Only the shape was off and the "fix" broke the graph: keep the valid original.
                logger.LogWarning("The shape fix returned an invalid roadmap, keeping the first one: {Problems}", fixedProblems);
                build = original;
            }

            if (RoadmapValidator.FindShapeProblems(build.Draft).Count > 0)
            {
                warnings.Add("The roadmap has few branches: it may look like a straight line.");
            }
        }

        var draft = build.Draft;

        // 4. Links
        if (options.Value.CheckLinks)
        {
            progress?.Report("Checking links…");
            var urls = draft.Nodes.SelectMany(n => n.Resources).Select(r => r.Url);
            var dead = await linkChecker.FindDeadLinksAsync(urls, ct);
            if (dead.Count > 0)
            {
                warnings.Add($"Removed broken links: {dead.Count}");
                draft = draft with
                {
                    Nodes = draft.Nodes
                        .Select(n => n with { Resources = n.Resources.Where(r => !dead.Contains(r.Url)).ToList() })
                        .ToList(),
                };
            }
        }

        var roadmap = new LearningRoadmap
        {
            Goal = profile.Goal,
            Summary = draft.Summary,
            Tags = draft.Tags,
            Nodes = draft.Nodes,
            Sources = research.Sources,
            GeneratedAt = time.GetUtcNow(),
        };

        // Models are bad at arithmetic, so the deadline check is done here, not in the summary.
        if (profile.DeadlineWeeks is > 0 && profile.HoursPerWeek > 0)
        {
            var budget = profile.HoursPerWeek * profile.DeadlineWeeks.Value;
            if (roadmap.TotalHours > budget)
            {
                warnings.Add(
                    $"The roadmap needs about {roadmap.TotalHours} h, but the deadline allows {budget} h " +
                    $"({profile.HoursPerWeek} h/week × {profile.DeadlineWeeks} weeks).");
            }
        }

        var o = options.Value;
        var model = build.Model ?? o.ActiveModel;
        var cost = !o.IsPaid
            ? "0 (free tier)"
            : usage.EstimateCostUsd(o.ActiveModel)?.ToString("0.000", CultureInfo.InvariantCulture) ?? "?";
        logger.LogInformation(
            "Roadmap '{Goal}' ready ({Model}): {Nodes} nodes, {Hours} h. Tokens in/out: {In}/{Out}, searches: {Searches}, cost ${Cost}",
            profile.Goal, model, roadmap.Nodes.Count, roadmap.TotalHours,
            usage.InputTokens, usage.OutputTokens, usage.WebSearches, cost);

        return new GenerationResult(roadmap, usage, warnings, model);
    }
}
