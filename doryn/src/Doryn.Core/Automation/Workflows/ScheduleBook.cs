using Doryn.Automation.Actions;

namespace Doryn.Automation.Workflows;

/// <summary>
/// The schedule-triggered active workflows and when each fires. A pure query over (from, to]: the daemon asks what fell
/// due since its last check, runs those, and moves on. Nothing here keeps state between calls.
/// </summary>
public sealed class ScheduleBook
{
    private readonly IReadOnlyList<(WorkflowDefinition Workflow, Cron Cron)> _entries;

    public ScheduleBook(IEnumerable<WorkflowDefinition> active) =>
        _entries = active.Where(w => w.Trigger is ScheduleTrigger)
            .OrderBy(w => w.Id, StringComparer.Ordinal)
            .Select(w => (w, Cron.Parse(((ScheduleTrigger)w.Trigger).Cron))).ToList();

    public int Count => _entries.Count;

    /// <summary>Workflows with a fire time in (<paramref name="from"/>, <paramref name="to"/>], each once, ordered by fire time then id.</summary>
    public IReadOnlyList<(WorkflowDefinition Workflow, DateTimeOffset At)> Due(DateTimeOffset from, DateTimeOffset to) =>
        _entries.Select(e => (e.Workflow, At: e.Cron.Next(from)))
            .Where(x => x.At <= to)
            .OrderBy(x => x.At).ThenBy(x => x.Workflow.Id, StringComparer.Ordinal)
            .ToList();

    /// <summary>The earliest fire time after <paramref name="after"/>, or null with no schedules.</summary>
    public DateTimeOffset? Next(DateTimeOffset after) => _entries.Count == 0 ? null : _entries.Min(e => e.Cron.Next(after));
}
