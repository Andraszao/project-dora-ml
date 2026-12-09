using System.Text.RegularExpressions;

namespace Doryn.Automation.Workflows;

/// <summary>
/// One phrase-trigger overlap: <see cref="Other"/>'s pattern accepts an example that <see cref="Owner"/> declares. Tier 1
/// tries phrase triggers in id order and takes the first match, so an overlap means one workflow silently shadows the
/// other for some requests. The activation gate and <see cref="PromotionGate.LoadActive"/> refuse overlapping sets
/// (mined rule "No shadowed routes", B-2).
/// <para>
/// Overlap is decided on the declared examples, not on the patterns' full languages: two patterns that share only
/// requests no example covers are not caught. Each example is still checked against every other pattern, in both
/// directions, so the requests an author named are guaranteed to reach their own workflow.
/// </para>
/// </summary>
public sealed record TriggerOverlap(string Owner, string Example, string Other)
{
    public override string ToString() =>
        $"example \"{Example}\" of '{Owner}' is also accepted by the phrase trigger of '{Other}' (of the two, Tier 1 tries '{(string.CompareOrdinal(Owner, Other) < 0 ? Owner : Other)}' first)";

    /// <summary>Every overlap among the phrase-triggered workflows, sorted by owner, other, example. A pure query; a
    /// pattern that doesn't compile is skipped (the validator reports it).</summary>
    public static IReadOnlyList<TriggerOverlap> Find(IEnumerable<WorkflowDefinition> workflows)
    {
        var phrases = new List<(string Id, PhraseTrigger Trigger, Regex Pattern)>();
        foreach (var wf in workflows.OrderBy(w => w.Id, StringComparer.Ordinal))
        {
            if (wf.Trigger is not PhraseTrigger trigger) continue;
            try { phrases.Add((wf.Id, trigger, PhraseTrigger.Compile(trigger.Pattern))); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException) { }
        }
        var found = new List<TriggerOverlap>();
        for (int i = 0; i < phrases.Count; i++)
            for (int j = 0; j < phrases.Count; j++)
            {
                if (i == j) continue;
                foreach (var example in phrases[i].Trigger.Examples)
                    if (PhraseTrigger.Accepts(phrases[j].Pattern, example)) found.Add(new TriggerOverlap(phrases[i].Id, example, phrases[j].Id));
            }
        return found;
    }
}
