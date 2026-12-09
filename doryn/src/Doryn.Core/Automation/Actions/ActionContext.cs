using System.Text;

namespace Doryn.Automation.Actions;

/// <summary>What an action may touch. Pure actions (json, math, text, schedule.next) need none.</summary>
[Flags]
public enum ActionScope
{
    None = 0,
    HttpRead = 1,
    HttpWrite = 2,
    FileRead = 4,
    FileWrite = 8,
    Schedule = 16,
}

public static class Scopes
{
    private static readonly (ActionScope Scope, string Name)[] Names =
    [
        (ActionScope.HttpRead, "http.read"), (ActionScope.HttpWrite, "http.write"), (ActionScope.FileRead, "file.read"),
        (ActionScope.FileWrite, "file.write"), (ActionScope.Schedule, "schedule"),
    ];

    public static ActionScope Parse(string name) =>
        Names.FirstOrDefault(n => n.Name == name) is { Name: not null } hit ? hit.Scope : throw new ArgumentException($"unknown scope '{name}'");

    public static IEnumerable<string> ToNames(ActionScope scopes) => Names.Where(n => (scopes & n.Scope) != 0).Select(n => n.Name);

    public static string Describe(ActionScope scopes) => scopes == ActionScope.None ? "none" : string.Join(", ", ToNames(scopes));
}

/// <summary>A failure an action reports on purpose (bad input, missing file, refused host). The run stops at that node.</summary>
public sealed class ActionException(string message) : Exception(message);

/// <summary>The permissions a workflow declared. The executor enforces them at run time, whatever the static checks said.</summary>
public sealed record Permissions(ActionScope Scopes, IReadOnlyList<string> HttpHosts, IReadOnlyList<string> FileRoots)
{
    public static readonly Permissions PureOnly = new(ActionScope.None, [], []);

    /// <summary>A relative path with no '..', no rooting and no backslashes, under one of <see cref="FileRoots"/>.</summary>
    public string? PathProblem(string path)
    {
        if (path.Length == 0 || path.Length > 400) return "path must be 1–400 characters";
        if (path.StartsWith('/') || path.Contains('\\') || path.Contains(':') || path.Contains('\0')) return $"'{path}' must be a relative path with forward slashes";
        var segments = path.Split('/');
        if (segments.Any(s => s is ".." or "." or "")) return $"'{path}' may not contain '.', '..' or empty segments";
        if (!FileRoots.Any(root => UnderRoot(path, root))) return $"'{path}' is outside the declared file roots ({string.Join(", ", FileRoots)})";
        return null;
    }

    public static bool UnderRoot(string path, string root)
    {
        string r = root.TrimEnd('/');
        return path == r || path.StartsWith(r + "/", StringComparison.Ordinal);
    }

    public string? UrlProblem(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            return $"'{url}' is not an absolute http(s) URL";
        if (!string.IsNullOrEmpty(uri.UserInfo)) return "URLs with credentials are refused";
        if (!HttpHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase)) return $"host '{uri.Host}' is not in the declared http_hosts";
        return null;
    }
}

public interface IFileStore
{
    string ReadText(string path);
    void WriteText(string path, string content);
    IReadOnlyList<string> List(string directory);
}

public readonly record struct HttpReply(int Status, string Body);

public interface IHttpTransport
{
    HttpReply Send(string method, string url, string? body);
}

public interface IClock
{
    DateTimeOffset Now { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset Now => DateTimeOffset.UtcNow;
}

public sealed class FixedClock(DateTimeOffset now) : IClock
{
    public DateTimeOffset Now { get; } = now;
}

/// <summary>Files under one directory on disk. Paths are checked again after resolving, so links can't lead outside it.</summary>
public sealed class SandboxFileStore(string root) : IFileStore
{
    public const int MaxBytes = 4 * 1024 * 1024;
    private readonly string _root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

    private string Resolve(string relative)
    {
        string full = Path.GetFullPath(Path.Combine(_root, relative));
        if (!full.StartsWith(_root, StringComparison.Ordinal)) throw new ActionException($"'{relative}' resolves outside the sandbox");
        // No component below the root may be a link (a linked directory would lead outside as surely as a linked file).
        string current = _root.TrimEnd(Path.DirectorySeparatorChar);
        foreach (var segment in full[_root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (info.LinkTarget is not null) throw new ActionException($"'{relative}' goes through a link; links are refused");
        }
        return full;
    }

    public string ReadText(string path)
    {
        string full = Resolve(path);
        if (!File.Exists(full)) throw new ActionException($"no file '{path}'");
        if (new FileInfo(full).Length > MaxBytes) throw new ActionException($"'{path}' is larger than {MaxBytes} bytes");
        return File.ReadAllText(full, Encoding.UTF8);
    }

    public void WriteText(string path, string content)
    {
        string full = Resolve(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        string temp = full + ".doryn-tmp";
        File.WriteAllText(temp, content, new UTF8Encoding(false));
        File.Move(temp, full, overwrite: true);
    }

    public IReadOnlyList<string> List(string directory)
    {
        string full = Resolve(directory);
        if (!Directory.Exists(full)) throw new ActionException($"no directory '{directory}'");
        return Directory.EnumerateFileSystemEntries(full).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal).ToList();
    }
}

/// <summary>In-memory files for dry runs: starts from a test's fixtures; writes stay in memory.</summary>
public sealed class FixtureFileStore(IReadOnlyDictionary<string, string> files) : IFileStore
{
    private readonly Dictionary<string, string> _files = new(files, StringComparer.Ordinal);

    public IReadOnlyDictionary<string, string> Files => _files;

    public string ReadText(string path) =>
        _files.TryGetValue(path, out var text) ? text : throw new ActionException($"no file '{path}'");

    public void WriteText(string path, string content) => _files[path] = content;

    public IReadOnlyList<string> List(string directory)
    {
        string prefix = directory.TrimEnd('/') + "/";
        var names = _files.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal))
            .Select(k => k[prefix.Length..].Split('/')[0]).Distinct().Order(StringComparer.Ordinal).ToList();
        return names.Count > 0 ? names : throw new ActionException($"no directory '{directory}'");
    }
}

/// <summary>A dry run's network: answers only from fixtures, matched on method and exact URL.</summary>
public sealed class FixtureHttpTransport(IReadOnlyList<(string Method, string Url, int Status, string Body)> replies) : IHttpTransport
{
    public HttpReply Send(string method, string url, string? body)
    {
        foreach (var r in replies)
            if (r.Method == method && r.Url == url) return new HttpReply(r.Status, r.Body);
        throw new ActionException($"dry run: no fixture for {method} {url}");
    }
}

/// <summary>The default live transport: offline-first, so every request is refused until the operator allows the network.</summary>
public sealed class OfflineHttpTransport : IHttpTransport
{
    public HttpReply Send(string method, string url, string? body) =>
        throw new ActionException($"{method} {url}: the network is off (start with --allow-network to let workflows use their declared hosts)");
}

/// <summary>The real network, with a timeout, no redirects and a response size limit.</summary>
public sealed class NetworkHttpTransport : IHttpTransport, IDisposable
{
    public const int MaxBytes = 1024 * 1024;
    private readonly HttpClient _client = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };

    public HttpReply Send(string method, string url, string? body)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        try
        {
            using var response = _client.Send(request, HttpCompletionOption.ResponseHeadersRead);
            using var stream = response.Content.ReadAsStream();
            var buffer = new byte[MaxBytes + 1];
            int total = 0, read;
            while (total <= MaxBytes && (read = stream.Read(buffer, total, buffer.Length - total)) > 0) total += read;
            if (total > MaxBytes) throw new ActionException($"response from {url} is larger than {MaxBytes} bytes");
            return new HttpReply((int)response.StatusCode, Encoding.UTF8.GetString(buffer, 0, total));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            throw new ActionException($"{method} {url} failed: {e.Message}");
        }
    }

    public void Dispose() => _client.Dispose();
}

/// <summary>What a run is connected to: files, network and clock. Permissions come from the workflow, not from here.</summary>
public sealed record ActionEnvironment(IFileStore Files, IHttpTransport Http, IClock Clock)
{
    public static readonly DateTimeOffset DefaultDryRunNow = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>A sealed environment for dry runs: fixture files and HTTP, a fixed clock.</summary>
    public static ActionEnvironment DryRun(IReadOnlyDictionary<string, string>? files = null,
                                           IReadOnlyList<(string, string, int, string)>? http = null, DateTimeOffset? now = null) =>
        new(new FixtureFileStore(files ?? new Dictionary<string, string>()), new FixtureHttpTransport(http ?? []),
            new FixedClock(now ?? DefaultDryRunNow));
}

/// <summary>Everything an action may reach. The executor builds one per run from the environment and the workflow's permissions.</summary>
public sealed class ActionContext(ActionEnvironment environment, Permissions permissions)
{
    public ActionEnvironment Environment { get; } = environment;
    public Permissions Permissions { get; } = permissions;
    public IClock Clock => Environment.Clock;

    // ---- guarded access: every action goes through these, so permissions hold at run time ----------------------------

    public string ReadFile(string path)
    {
        Require(ActionScope.FileRead);
        if (Permissions.PathProblem(path) is { } p) throw new ActionException(p);
        return Environment.Files.ReadText(path);
    }

    public void WriteFile(string path, string content)
    {
        Require(ActionScope.FileWrite);
        if (Permissions.PathProblem(path) is { } p) throw new ActionException(p);
        Environment.Files.WriteText(path, content);
    }

    public IReadOnlyList<string> ListFiles(string path)
    {
        Require(ActionScope.FileRead);
        if (Permissions.PathProblem(path) is { } p) throw new ActionException(p);
        return Environment.Files.List(path);
    }

    public HttpReply Fetch(string method, string url, string? body)
    {
        Require(method == "GET" ? ActionScope.HttpRead : ActionScope.HttpWrite);
        if (Permissions.UrlProblem(url) is { } p) throw new ActionException(p);
        return Environment.Http.Send(method, url, body);
    }

    private void Require(ActionScope scope)
    {
        if ((Permissions.Scopes & scope) == 0)
            throw new ActionException($"scope {Scopes.Describe(scope)} was not granted to this workflow");
    }
}
