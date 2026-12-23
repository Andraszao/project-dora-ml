namespace Doryn.PostHorizon.W1A_Hygiene;

/// <summary>What one call gave: its value, or the exception it threw (its type and message). The harness calls code
/// that may throw on a trap, and a throw is an outcome to compare like any other.</summary>
public readonly record struct CallOutcome<T>(T? Value, string? Error)
{
    public bool Threw => Error is not null;

    public static CallOutcome<T> Of(Func<T> call)
    {
        try { return new CallOutcome<T>(call(), null); }
        catch (Exception e) { return new CallOutcome<T>(default, e.GetType().FullName + ": " + e.Message); }
    }
}

/// <summary>A valid input whose answer changed after a trap: what it gave before any trap, what the trap gave, and
/// what the valid input gave right after the trap.</summary>
public sealed record StaleStateLeak<TInput, TResult>(int Valid, int Trap, TInput ValidInput, TInput TrapInput,
                                                     CallOutcome<TResult> Before, CallOutcome<TResult> Trapped, CallOutcome<TResult> After);

/// <summary>The harness's reading: how many valid → trap → valid sequences ran, and every one that leaked.</summary>
public sealed record StaleStateReport<TInput, TResult>(int Sequences, IReadOnlyList<StaleStateLeak<TInput, TResult>> Leaks)
{
    public bool Clean => Leaks.Count == 0;
}

/// <summary>
/// EXPERIMENTAL (ph/README.md). Checks that no state leaks from one request into the next (CLAUDE.md, "Stateless
/// requests"): each valid input is called once before any trap, and then again right after every trap; the call after
/// the trap must give what the first call gave. Generic over the input, the result and the comparison, so any brick can
/// run it on its own entry point (a reader, a guard, a cache, a planner). Deterministic: inputs run in the order given.
/// </summary>
public static class StaleStateHarness
{
    /// <summary>Runs every valid → trap → valid sequence over one instance of the code under test.</summary>
    /// <param name="call">The entry point, called on one instance throughout, so whatever it keeps between calls stays.</param>
    /// <param name="valid">Inputs whose answers must not change.</param>
    /// <param name="traps">Inputs that might leave state behind (too long, malformed, an earlier mode switch...).</param>
    /// <param name="same">When two results count as the same answer (never reference equality of fresh objects).</param>
    public static StaleStateReport<TInput, TResult> Run<TInput, TResult>(Func<TInput, TResult> call, IReadOnlyList<TInput> valid,
                                                                         IReadOnlyList<TInput> traps, Func<TResult, TResult, bool> same)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(same);
        if (valid.Count == 0 || traps.Count == 0) throw new ArgumentException("the harness needs at least one valid input and one trap");
        var before = new CallOutcome<TResult>[valid.Count];
        for (int v = 0; v < valid.Count; v++)
        {
            var input = valid[v];
            before[v] = CallOutcome<TResult>.Of(() => call(input));
        }
        var leaks = new List<StaleStateLeak<TInput, TResult>>();
        for (int t = 0; t < traps.Count; t++)
            for (int v = 0; v < valid.Count; v++)
            {
                var (trap, input) = (traps[t], valid[v]);
                var trapped = CallOutcome<TResult>.Of(() => call(trap));
                var after = CallOutcome<TResult>.Of(() => call(input));
                if (!Same(before[v], after, same)) leaks.Add(new(v, t, input, trap, before[v], trapped, after));
            }
        return new StaleStateReport<TInput, TResult>(valid.Count * traps.Count, leaks);
    }

    /// <summary>Two outcomes are the same answer when both threw the same exception type and message, or both returned
    /// results that <paramref name="same"/> calls equal.</summary>
    public static bool Same<TResult>(CallOutcome<TResult> a, CallOutcome<TResult> b, Func<TResult, TResult, bool> same) =>
        a.Threw || b.Threw ? a.Error == b.Error : same(a.Value!, b.Value!);

    /// <summary>A comparison by a text fingerprint of each result, compared ordinally.</summary>
    public static Func<T, T, bool> ByText<T>(Func<T, string> fingerprint) =>
        (a, b) => string.Equals(fingerprint(a), fingerprint(b), StringComparison.Ordinal);
}
