using System.Globalization;
using Doryn.Automation;

namespace Doryn.Cli;

/// <summary>A command-line mistake: printed with the usage line, exit code 2.</summary>
public sealed class UsageException(string message) : Exception(message);

/// <summary>
/// Positional words plus <c>--name value</c>, <c>--name=value</c> and boolean <c>--flag</c> options. Each command states
/// the options it accepts (<see cref="Expect"/>), so a misspelt option is an error, never silently ignored.
/// </summary>
public sealed class Args
{
    /// <summary>Options that take no value.</summary>
    public static readonly HashSet<string> Flags =
        ["trace-latent", "json", "markdown", "plan", "allow-network", "no-crystallize", "no-schedules", "help", "schema-mask"];

    private readonly Dictionary<string, string?> _options = new(StringComparer.Ordinal);

    /// <summary>A last option with no value: reported by <see cref="Expect"/>, after it has said whether the name exists.</summary>
    private string? _valueMissing;

    public IReadOnlyList<string> Positional { get; }

    private Args(List<string> positional) => Positional = positional;

    public static Args Parse(IReadOnlyList<string> argv)
    {
        var positional = new List<string>();
        var args = new Args(positional);
        for (int i = 0; i < argv.Count; i++)
        {
            string a = argv[i];
            if (a == "--")
            {
                positional.AddRange(argv.Skip(i + 1));
                break;
            }
            if (!a.StartsWith("--", StringComparison.Ordinal) || a.Length == 2)
            {
                positional.Add(a);
                continue;
            }
            string name = a[2..];
            string? value = null;
            int eq = name.IndexOf('=');
            if (eq >= 0) (name, value) = (name[..eq], name[(eq + 1)..]);
            else if (!Flags.Contains(name))
            {
                if (i + 1 >= argv.Count) args._valueMissing = name;
                else value = argv[++i];
            }
            if (Flags.Contains(name) && value is not null) throw new UsageException($"--{name} takes no value");
            if (!args._options.TryAdd(name, value)) throw new UsageException($"--{name} given twice");
        }
        return args;
    }

    /// <summary>Refuses options the command doesn't take and a wrong number of positional words.</summary>
    public Args Expect(int minPositional, int maxPositional, params string[] options)
    {
        foreach (var name in _options.Keys)
            if (!options.Contains(name)) throw new UsageException($"unknown option --{name}" + Suggest.DidYouMean(name, options, "--"));
        if (_valueMissing is not null) throw new UsageException($"--{_valueMissing} needs a value");
        if (Positional.Count < minPositional) throw new UsageException("missing argument");
        if (Positional.Count > maxPositional) throw new UsageException($"unexpected argument '{Positional[maxPositional]}'");
        return this;
    }

    public bool Has(string name) => _options.ContainsKey(name);

    public string? Option(string name) => _options.GetValueOrDefault(name);

    public string Option(string name, string fallback) => _options.GetValueOrDefault(name) ?? fallback;

    public int Int(string name, int fallback, int min, int max)
    {
        if (Option(name) is not { } text) return fallback;
        if (!int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int v) || v < min || v > max)
            throw new UsageException($"--{name} must be an integer in {min}..{max}");
        return v;
    }

    public ulong ULong(string name, ulong fallback)
    {
        if (Option(name) is not { } text) return fallback;
        return ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong v)
            ? v : throw new UsageException($"--{name} must be a non-negative integer");
    }

    public float Float(string name, float fallback, float min, float max)
    {
        if (Option(name) is not { } text) return fallback;
        if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) || !(v >= min && v <= max))
            throw new UsageException($"--{name} must be a number in {min}..{max}");
        return v;
    }

    public IReadOnlyList<int> IntList(string name, IReadOnlyList<int> fallback, int min, int max)
    {
        if (Option(name) is not { } text) return fallback;
        var values = new List<int>();
        foreach (var part in text.Split(',', StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int v) || v < min || v > max)
                throw new UsageException($"--{name} must be a comma-separated list of integers in {min}..{max}");
            values.Add(v);
        }
        return values;
    }
}
