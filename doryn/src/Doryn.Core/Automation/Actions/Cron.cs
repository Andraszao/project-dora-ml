using System.Globalization;

namespace Doryn.Automation.Actions;

/// <summary>
/// A 5-field cron schedule (minute hour day-of-month month day-of-week, UTC) with *, numbers, lists, ranges and steps.
/// As in Vixie cron: when both day fields are restricted (neither starts with '*'), a day matching either fires;
/// otherwise a day must match both (so "*/2" in day-of-month still means odd days).
/// Day-of-week 0 and 7 are Sunday. A schedule that can never fire (Feb 30) is refused when parsed.
/// </summary>
public sealed class Cron
{
    private readonly bool[] _minute = new bool[60], _hour = new bool[24], _dom = new bool[32], _month = new bool[13], _dow = new bool[8];
    private readonly bool _domRestricted, _dowRestricted;

    private Cron(string expression)
    {
        var f = expression.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (f.Length != 5) throw new FormatException("cron needs 5 fields: minute hour day-of-month month day-of-week");
        Fill("minute", f[0], 0, 59, _minute);
        Fill("hour", f[1], 0, 23, _hour);
        _domRestricted = Fill("day-of-month", f[2], 1, 31, _dom);
        Fill("month", f[3], 1, 12, _month);
        _dowRestricted = Fill("day-of-week", f[4], 0, 7, _dow);
        if (_dow[7]) _dow[0] = true;
        if (TryNext(new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero)) is null)
            throw new FormatException($"cron '{expression}' never fires (no such date)");
    }

    public static Cron Parse(string expression) => new(expression);

    public static bool TryParse(string expression, out Cron? cron, out string? error)
    {
        try
        {
            cron = new Cron(expression);
            error = null;
            return true;
        }
        catch (FormatException e)
        {
            cron = null;
            error = e.Message;
            return false;
        }
    }

    /// <summary>The first matching minute strictly after <paramref name="after"/>.</summary>
    public DateTimeOffset Next(DateTimeOffset after) => TryNext(after) ?? throw new InvalidOperationException("the schedule never fires");

    /// <summary>Null only if nothing matches within 9 years (enough for Feb 29 across a skipped century leap year).</summary>
    private DateTimeOffset? TryNext(DateTimeOffset after)
    {
        var t = after.ToUniversalTime();
        t = new DateTimeOffset(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0, TimeSpan.Zero).AddMinutes(1);
        var limit = t.AddYears(9);
        while (t < limit)
        {
            if (!_month[t.Month]) { t = new DateTimeOffset(t.Year, t.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(1); continue; }
            if (!DayMatches(t)) { t = new DateTimeOffset(t.Year, t.Month, t.Day, 0, 0, 0, TimeSpan.Zero).AddDays(1); continue; }
            if (!_hour[t.Hour]) { t = new DateTimeOffset(t.Year, t.Month, t.Day, t.Hour, 0, 0, TimeSpan.Zero).AddHours(1); continue; }
            if (!_minute[t.Minute]) { t = t.AddMinutes(1); continue; }
            return t;
        }
        return null;
    }

    private bool DayMatches(DateTimeOffset t)
    {
        bool dom = _dom[t.Day], dow = _dow[(int)t.DayOfWeek];
        return _domRestricted && _dowRestricted ? dom || dow : dom && dow;
    }

    /// <summary>Marks the values a field allows; returns false when the field starts with '*' (Vixie's "unrestricted").</summary>
    private static bool Fill(string name, string field, int min, int max, bool[] allowed)
    {
        try { return FillField(field, min, max, allowed); }
        catch (FormatException e) { throw new FormatException($"{name}: {e.Message}"); }
    }

    private static bool FillField(string field, int min, int max, bool[] allowed)
    {
        foreach (var part in field.Split(','))
        {
            var (range, stepText) = part.Split('/') switch
            {
                [var r] => (r, "1"),
                [var r, var s] => (r, s),
                _ => throw new FormatException($"bad cron field '{field}'"),
            };
            if (!int.TryParse(stepText, NumberStyles.None, CultureInfo.InvariantCulture, out int step) || step < 1) throw new FormatException($"bad step in '{part}'");
            int lo, hi;
            if (range == "*") (lo, hi) = (min, max);
            else if (range.Split('-') is [var a, var b]) (lo, hi) = (Value(a, min, max), Value(b, min, max));
            else (lo, hi) = (Value(range, min, max), stepText == "1" ? Value(range, min, max) : max);
            if (lo > hi) throw new FormatException($"empty range '{part}'");
            for (int v = lo; v <= hi; v += step) allowed[v] = true;
        }
        return !field.StartsWith('*');
    }

    private static int Value(string s, int min, int max) =>
        int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int v) && v >= min && v <= max ? v : throw new FormatException($"'{s}' is outside {min}–{max}");
}
