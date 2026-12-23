using Doryn.Automation.Actions;
using Doryn.Automation.Workflows;
using Doryn.PostHorizon.W0_Seam;
using Doryn.Training;

namespace Doryn.PostHorizon.W2A_Route1;

/// <summary>
/// What Route 1 is built from, once a process: Pass 2's sources (the lexicon's roles and the families' replies), the
/// training pairs the cue table learns from (each request with its gold output in register form, view 1), the registry
/// the plans run in and its validator, and the O families' refusals, normalised as the exact reply rule reads them (a
/// reply among them declines; any other asks).
/// </summary>
public sealed class RouteSources
{
    public RouteSources(DataSources sources, IReadOnlyList<(string Request, string Output)> training, ActionRegistry registry)
    {
        Sources = sources;
        Training = training;
        Registry = registry;
        Validator = new WorkflowValidator(registry);
        Refusals = sources.Families.Where(f => f.Category == Category.O && f.Reply is not null)
            .Select(f => PlanScorer.NormalizeReply(f.Reply!)).ToHashSet(StringComparer.Ordinal);
        _base = new Lazy<RouteState>(() => RouteState.Build(this, sources.Roles, 0));
    }

    private readonly Lazy<RouteState> _base;

    /// <summary>The state over the lexicon's own roles (no teach store), built once and shared by every route without one.</summary>
    public RouteState BaseState => _base.Value;

    public DataSources Sources { get; }

    public IReadOnlyList<(string Request, string Output)> Training { get; }

    public ActionRegistry Registry { get; }

    public WorkflowValidator Validator { get; }

    public IReadOnlySet<string> Refusals { get; }

    /// <summary>Pass 2's sources and training split, as W0's <see cref="CueTable.OfTraining"/> reads them.</summary>
    public static RouteSources Of(PhData data, ActionRegistry? registry = null) =>
        new(data.Sources, [.. data.Train.Select(e => (e.Request, data.InView(e, CueReader.View).Output))], registry ?? ActionRegistry.Default());

    /// <summary>Whether a reply, normalised, is one of the O families' refusals: the engine declines, it doesn't ask.</summary>
    public bool IsRefusal(string reply) => Refusals.Contains(PlanScorer.NormalizeReply(reply));
}

/// <summary>
/// The roles a route reads at one teach-store version, and everything built on them: the guards (G1 to G4 over those
/// roles' cues and the families' replies), W0's cue reader and the cue table of the training pairs read by it. A taught
/// phrase is one more cue of its role, so it grounds that role's action for G2 and names it for the table's key.
/// </summary>
public sealed class RouteState
{
    private RouteState(ulong version, IReadOnlyDictionary<string, Role> roles, PlanGuards guards, CueReader reader, CueTable table) =>
        (Version, Roles, Guards, Reader, Table) = (version, roles, guards, reader, table);

    /// <summary>The teach store's version these were built at (0 without a store).</summary>
    public ulong Version { get; }

    public IReadOnlyDictionary<string, Role> Roles { get; }

    public PlanGuards Guards { get; }

    public CueReader Reader { get; }

    public CueTable Table { get; }

    /// <summary>Builds the state over <paramref name="roles"/>: reads every training request once (a few seconds on Pass 2's 24,640).</summary>
    public static RouteState Build(RouteSources sources, IReadOnlyDictionary<string, Role> roles, ulong version)
    {
        var guards = new PlanGuards(roles, sources.Sources.Families, sources.Registry);
        var reader = new CueReader(roles, guards);
        return new RouteState(version, roles, guards, reader, CueTable.Build(reader, sources.Training));
    }
}
