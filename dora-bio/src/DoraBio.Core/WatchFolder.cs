namespace DoraBio.Core;

/// <summary>One file as a poll of the watched folder sees it.</summary>
/// <param name="Name">File name (no folder).</param>
/// <param name="Length">Size in bytes.</param>
/// <param name="LastWriteUtc">Last-write time, UTC.</param>
public sealed record FileSnapshot(string Name, long Length, DateTime LastWriteUtc);

/// <summary>
/// Decides when a file in a watched folder is finished (brick 53): pure, so its rules are tested without waiting. A file
/// is ready when two consecutive polls see the same size and last-write time and the size is above 0. Acquisition
/// software writes a file over seconds, and a reader that starts early gets half a stack; a writer that pauses for longer
/// than two polls can still be read early (network shares, which report sizes late, make that likelier), which is why the
/// interval is an option and why a file that fails to decode is retried once it changes.
/// </summary>
public sealed class IngestTracker
{
    /// <summary>Consecutive polls that must see a file unchanged before it is ready.</summary>
    public const int StablePolls = 2;

    /// <summary>The image files the folder watches for, matched ignoring case (Windows software often writes .TIF).</summary>
    public static readonly IReadOnlyList<string> Extensions = [".tif", ".tiff", ".png", ".mrc"];

    /// <summary>
    /// Names ending in these, ignoring case, are partial or temporary files and never ingested: browsers' and copy tools'
    /// partial downloads, editors' swap and backup files, and DORA's own output in progress.
    /// </summary>
    public static readonly IReadOnlyList<string> IgnoredSuffixes =
        [".tmp", ".part", ".partial", ".crdownload", ".download", ".filepart", ".swp", "~", WatchFolder.PartialSuffix];

    private sealed class State
    {
        public long Length;
        public DateTime LastWriteUtc;
        public int Seen;        // consecutive polls with this size and time
        public bool Done;       // denoised, or skipped because its output exists
        public bool Failed;     // failed to denoise: waits for a change
    }

    private readonly Dictionary<string, State> _files = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether <paramref name="name"/> is a file the folder ingests: an image extension, not hidden (a leading dot) or a
    /// lock file (a leading ~), and no temporary suffix.
    /// </summary>
    public static bool IsCandidate(string name)
    {
        if (name.Length == 0 || name[0] is '.' or '~') return false;
        foreach (string suffix in IgnoredSuffixes)
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return false;
        string extension = Path.GetExtension(name);
        return Extensions.Any(e => extension.Equals(e, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Takes one poll of the folder and returns the files that are ready now, in ordinal name order: unchanged since the
    /// previous poll, not empty, and neither done nor failed since they last changed. A file that changes starts over, and
    /// one that disappears is forgotten.
    /// </summary>
    public IReadOnlyList<string> Observe(IEnumerable<FileSnapshot> poll)
    {
        var present = new HashSet<string>(StringComparer.Ordinal);
        var ready = new List<string>();
        foreach (var file in poll)
        {
            if (!IsCandidate(file.Name)) continue;
            present.Add(file.Name);
            if (!_files.TryGetValue(file.Name, out var state))
            {
                _files[file.Name] = new State { Length = file.Length, LastWriteUtc = file.LastWriteUtc, Seen = 1 };
                continue;
            }
            bool unchanged = state.Length == file.Length && state.LastWriteUtc == file.LastWriteUtc;
            if (unchanged)
                state.Seen++;
            else
            {
                // A new version of the file: wait for it to settle again, and give it another chance if it failed.
                (state.Length, state.LastWriteUtc, state.Seen, state.Done, state.Failed) = (file.Length, file.LastWriteUtc, 1, false, false);
            }
            if (!state.Done && !state.Failed && state.Seen >= StablePolls && file.Length > 0) ready.Add(file.Name);
        }
        foreach (string gone in _files.Keys.Where(k => !present.Contains(k)).ToList()) _files.Remove(gone);
        ready.Sort(StringComparer.Ordinal);
        return ready;
    }

    /// <summary>The file is finished with (denoised, or skipped because its output exists) until it changes.</summary>
    public void MarkDone(string name)
    {
        if (_files.TryGetValue(name, out var state)) state.Done = true;
    }

    /// <summary>The file failed to denoise: it is retried only after its size or last-write time changes.</summary>
    public void MarkFailed(string name)
    {
        if (_files.TryGetValue(name, out var state)) state.Failed = true;
    }

    /// <summary>Whether any file seen in the last poll is still waiting to be ready or processed.</summary>
    public bool Pending => _files.Values.Any(s => !s.Done && !s.Failed);
}

/// <summary>A <c>dora-bio watch</c> run (brick 53).</summary>
public sealed record WatchRequest
{
    /// <summary>The folder to watch (only files directly in it).</summary>
    public required string Input { get; init; }

    /// <summary>Where the outputs go: a separate folder, never the watched one or inside it.</summary>
    public required string Output { get; init; }

    /// <summary>The model, loaded once for the whole run.</summary>
    public required LoadedModel Model { get; init; }

    /// <summary>The correlated-noise model, if any.</summary>
    public LoadedModel? CorrelatedModel { get; init; }

    /// <summary>Whether to write each output's report beside it (<c>&lt;stem&gt;_denoised_report.html</c>).</summary>
    public bool Report { get; init; }

    /// <summary>Milliseconds between polls.</summary>
    public int PollMilliseconds { get; init; } = WatchFolder.DefaultPollMilliseconds;

    /// <summary>Process what is there, then exit once nothing is pending (instead of watching until stopped).</summary>
    public bool Once { get; init; }
}

/// <summary>What a watch run did.</summary>
/// <param name="Denoised">Files denoised.</param>
/// <param name="Skipped">Files skipped because their output already existed.</param>
/// <param name="Failed">Files that failed (each retried only after it changes).</param>
public sealed record WatchSummary(int Denoised, int Skipped, int Failed);

/// <summary>
/// <c>dora-bio watch</c> (brick 53): denoises every finished image that appears in a folder into a separate folder, so an
/// acquisition PC can hand files to DORA as it writes them. It ingests a file only once <see cref="IngestTracker"/> says it
/// is finished and it opens for shared reading, and publishes each output by writing a hidden temporary file in the output
/// folder, flushing it to disk and renaming it into place, so a script polling the output folder never sees half a
/// stack. It never overwrites an output (which also makes a restart resume), never moves or changes an input, and sends
/// every file through <see cref="Pipeline.Denoise"/>, so each output equals <c>dora-bio denoise</c>'s byte for byte.
/// </summary>
public static class WatchFolder
{
    /// <summary>The suffix of an output still being written (as <c>.&lt;name&gt;.dora-partial</c>, hidden).</summary>
    public const string PartialSuffix = ".dora-partial";

    /// <summary>The default poll interval.</summary>
    public const int DefaultPollMilliseconds = 2000;

    /// <summary>
    /// Why <paramref name="output"/> can't receive a watch of <paramref name="input"/>, or null if it can. Both are made
    /// canonical first (full paths, no trailing separator); the output is refused when it equals the input or lies inside
    /// it, judged on whole path components, so <c>/data/in_denoised</c> is accepted beside <c>/data/in</c>. Case is
    /// ignored except on Linux, whose file systems are case-sensitive.
    /// </summary>
    public static string? Refusal(string input, string output)
    {
        string i = Canonical(input), o = Canonical(output);
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (string.Equals(i, o, comparison))
            return "--out is the watched folder: outputs there would be watched too. Give a separate folder.";
        if (o.StartsWith(i + Path.DirectorySeparatorChar, comparison) || o.StartsWith(i + Path.AltDirectorySeparatorChar, comparison))
            return "--out is inside the watched folder: give a folder outside it.";
        return null;
    }

    private static string Canonical(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>Where a file's output goes: <c>&lt;out&gt;/&lt;stem&gt;_denoised.tif</c>.</summary>
    public static string OutputFor(string outputFolder, string inputName) =>
        Path.Combine(outputFolder, Path.GetFileNameWithoutExtension(inputName) + "_denoised.tif");

    /// <summary>The hidden temporary file an output is written to before it is renamed into place.</summary>
    public static string TemporaryFor(string finalPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(finalPath)) ?? "", "." + Path.GetFileName(finalPath) + PartialSuffix);

    /// <summary>
    /// The files directly in <paramref name="folder"/>, as a poll sees them. A file that disappears between the listing and
    /// reading its size (a writer renaming its .part file, say) is left out, not an error.
    /// </summary>
    public static IReadOnlyList<FileSnapshot> Snapshot(string folder)
    {
        var files = new List<FileSnapshot>();
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
        {
            try
            {
                files.Add(new FileSnapshot(file.Name, file.Length, file.LastWriteTimeUtc));
            }
            catch (FileNotFoundException)
            {
                // Gone since the listing: the next poll sees what replaced it.
            }
        }
        return files;
    }

    /// <summary>
    /// Deletes what a killed run left in the output folder: hidden files ending in <see cref="PartialSuffix"/>, which are
    /// never finished outputs. Returns how many.
    /// </summary>
    public static int RemoveLeftovers(string outputFolder)
    {
        int removed = 0;
        foreach (var file in new DirectoryInfo(outputFolder).EnumerateFiles())
        {
            if (!file.Name.StartsWith('.') || !file.Name.EndsWith(PartialSuffix, StringComparison.Ordinal)) continue;
            file.Delete();
            removed++;
        }
        return removed;
    }

    /// <summary>
    /// Whether the file opens for reading while allowing only other readers. On Windows this fails while the acquisition
    /// software still holds the file open for writing; on Linux and macOS locks are advisory, so it succeeds and the
    /// two-poll rule is what covers an active writer.
    /// </summary>
    public static bool OpensForSharedRead(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Writes a file so that its final name only ever holds the whole file: <paramref name="write"/> writes the temporary
    /// file (<see cref="TemporaryFor"/>, overwriting any leftover), which is then flushed to disk and renamed to
    /// <paramref name="finalPath"/> (one rename within one folder: <c>rename(2)</c> on Linux and macOS, <c>MoveFileEx</c> on
    /// Windows, which with <paramref name="replace"/> replaces an existing file in the same single step). On any failure,
    /// the cancellation included, the temporary file is deleted and the final name is untouched.
    /// </summary>
    /// <param name="finalPath">The name the whole file appears under.</param>
    /// <param name="write">Writes the file to the path it is given.</param>
    /// <param name="replace">
    /// Whether an existing file of that name is replaced. Never for an output (outputs are never overwritten); for an
    /// output's report, which is only written right after its output was, an existing one is stale and replaced.
    /// </param>
    /// <exception cref="IOException"><paramref name="finalPath"/> already exists and <paramref name="replace"/> is false.</exception>
    public static void Publish(string finalPath, Action<string> write, bool replace = false)
    {
        string temporary = TemporaryFor(finalPath);
        try
        {
            write(temporary);
            using (var stream = new FileStream(temporary, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                stream.Flush(flushToDisk: true);
            File.Move(temporary, finalPath, overwrite: replace);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Removed at the next start (RemoveLeftovers).
        }
    }

    /// <summary>
    /// Watches until <paramref name="cancellation"/> fires (or, with <see cref="WatchRequest.Once"/>, until nothing is
    /// pending), denoising each finished file once.
    /// </summary>
    /// <exception cref="ArgumentException">The folders are refused (<see cref="Refusal"/>), the watched one doesn't exist, or the poll is under 10 ms.</exception>
    public static WatchSummary Run(WatchRequest r, Action<string>? log = null, CancellationToken cancellation = default)
    {
        void Log(string line) => log?.Invoke(line);
        if (Refusal(r.Input, r.Output) is { } refusal) throw new ArgumentException(refusal);
        if (!Directory.Exists(r.Input)) throw new ArgumentException($"--in {r.Input}: no such folder.");
        if (r.PollMilliseconds < 10) throw new ArgumentException("--poll-ms must be at least 10.");
        Directory.CreateDirectory(r.Output);
        int leftovers = RemoveLeftovers(r.Output);
        if (leftovers > 0) Log($"🧹 removed {leftovers} unfinished output{(leftovers == 1 ? "" : "s")} left by an earlier run");
        Log($"👀 watching {r.Input} every {r.PollMilliseconds} ms → {r.Output}" + (r.Once ? " (until nothing is pending)" : " (Ctrl+C stops)"));

        var tracker = new IngestTracker();
        int denoised = 0, skipped = 0, failed = 0;
        try
        {
            while (true)
            {
                foreach (string name in tracker.Observe(Snapshot(r.Input)))
                {
                    cancellation.ThrowIfCancellationRequested();
                    string input = Path.Combine(r.Input, name), output = OutputFor(r.Output, name);
                    if (File.Exists(output))
                    {
                        Log($"⏭️  {name}: {Path.GetFileName(output)} already exists; never overwritten, so skipped");
                        tracker.MarkDone(name);
                        skipped++;
                        continue;
                    }
                    if (!OpensForSharedRead(input)) continue;   // still held by its writer: try again next poll
                    string? report = r.Report ? SaveTargets.ReportFor(output) : null;
                    try
                    {
                        DenoiseOutcome? outcome = null;
                        Publish(output, temporary => outcome = Pipeline.Denoise(new DenoiseRequest
                        {
                            Input = input, Output = temporary, Model = r.Model, CorrelatedModel = r.CorrelatedModel,
                            Report = report is null ? null : TemporaryFor(report),
                        }, null, cancellation));
                        // The report describes the output under its final name, so it is written again once that exists. A
                        // report already there can't describe this output, which didn't exist a moment ago (a killed run's, or
                        // one left after its output was deleted): it is stale and replaced, in one rename.
                        if (report is not null && outcome?.Report is { } data)
                            Publish(report, temporary => DenoiseReport.Write(temporary, data with { Output = output }), replace: true);
                        tracker.MarkDone(name);
                        denoised++;
                        Log($"✨ {name} → {Path.GetFileName(output)} ({outcome!.Planes} plane{(outcome.Planes == 1 ? "" : "s")}" +
                            $"{(report is null ? "" : ", report beside it")})");
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        if (report is not null) TryDelete(TemporaryFor(report));
                        tracker.MarkFailed(name);
                        failed++;
                        Log($"⚠️  {name}: {e.Message} (tried again when the file changes)");
                    }
                }
                if (r.Once && !tracker.Pending) break;
                if (cancellation.WaitHandle.WaitOne(r.PollMilliseconds)) break;
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped mid-file: Publish has removed its temporary file.
        }
        Log($"✅ {denoised} denoised, {skipped} skipped (output existed), {failed} failed" +
            (cancellation.IsCancellationRequested ? "; stopped" : ""));
        return new WatchSummary(denoised, skipped, failed);
    }
}
