using DoraBio.Core.Data;
using DoraBio.Core.IO;
using DoraBio.Core.Nn;
using Xunit;

namespace DoraBio.Core.Tests;

/// <summary>
/// Brick 53, part 2: the watch folder. A file is ingested only once it is finished, an output appears under its final
/// name only when complete, nothing is ever overwritten, and the output folder can't be the watched one or inside it.
/// </summary>
[Trait(Bricks.Trait, Bricks.PilotIo)]
public class WatchFolderTests
{
    private static readonly DateTime T0 = new(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);

    private static FileSnapshot F(string name, long length, int second = 0) => new(name, length, T0.AddSeconds(second));

    [Theory]
    [InlineData("cells.tif", true)]
    [InlineData("CELLS.TIF", true)]
    [InlineData("stack.Tiff", true)]
    [InlineData("plane.PNG", true)]
    [InlineData("volume.mrc", true)]
    [InlineData(".hidden.tif", false)]
    [InlineData("~lock.tif", false)]
    [InlineData("cells.tif.part", false)]
    [InlineData("cells.TIF.TMP", false)]
    [InlineData("cells.tif.crdownload", false)]
    [InlineData("cells.tif.FILEPART", false)]
    [InlineData("cells.tif~", false)]
    [InlineData(".cells_denoised.tif.dora-partial", false)]
    [InlineData("notes.txt", false)]
    [InlineData("cells.jpg", false)]
    public void OnlyFinishedImageNamesAreCandidatesInAnyCase(string name, bool candidate) =>
        Assert.Equal(candidate, IngestTracker.IsCandidate(name));

    [Fact]
    public void AGrowingFileIsNeverReadyAndAStableOneIsAfterTwoPolls()
    {
        var tracker = new IngestTracker();
        Assert.Empty(tracker.Observe([F("a.tif", 100, 1)]));
        Assert.Empty(tracker.Observe([F("a.tif", 200, 2)]));
        Assert.Empty(tracker.Observe([F("a.tif", 300, 3)]));
        Assert.Equal(["a.tif"], tracker.Observe([F("a.tif", 300, 3)]));
    }

    [Fact]
    public void ALastWriteTimeChangeAloneResetsTheWait()
    {
        var tracker = new IngestTracker();
        Assert.Empty(tracker.Observe([F("a.tif", 300, 3)]));
        Assert.Empty(tracker.Observe([F("a.tif", 300, 4)]));     // same size, rewritten
        Assert.Equal(["a.tif"], tracker.Observe([F("a.tif", 300, 4)]));
    }

    [Fact]
    public void AnEmptyFileIsNeverReady()
    {
        var tracker = new IngestTracker();
        for (int poll = 0; poll < 4; poll++) Assert.Empty(tracker.Observe([F("a.tif", 0)]));
    }

    [Fact]
    public void APartFileRenamedIntoPlaceStillNeedsTwoStablePolls()
    {
        var tracker = new IngestTracker();
        Assert.Empty(tracker.Observe([F("a.tif.part", 300)]));
        Assert.Empty(tracker.Observe([F("a.tif.part", 300)]));
        Assert.Empty(tracker.Observe([F("a.tif", 300)]));       // first sighting under its real name
        Assert.Equal(["a.tif"], tracker.Observe([F("a.tif", 300)]));
    }

    [Fact]
    public void DoneAndFailedFilesWaitForAChangeAndReadyFilesComeInNameOrder()
    {
        var tracker = new IngestTracker();
        tracker.Observe([F("b.tif", 10), F("a.tif", 10), F("c.tif", 10)]);
        Assert.Equal(["a.tif", "b.tif", "c.tif"], tracker.Observe([F("c.tif", 10), F("b.tif", 10), F("a.tif", 10)]));
        tracker.MarkDone("a.tif");
        tracker.MarkFailed("b.tif");
        Assert.True(tracker.Pending);                           // c.tif hasn't been processed
        tracker.MarkDone("c.tif");
        Assert.False(tracker.Pending);
        Assert.Empty(tracker.Observe([F("a.tif", 10), F("b.tif", 10), F("c.tif", 10)]));
        // b.tif is rewritten: it gets another chance once it settles again.
        Assert.Empty(tracker.Observe([F("a.tif", 10), F("b.tif", 20, 5), F("c.tif", 10)]));
        Assert.Equal(["b.tif"], tracker.Observe([F("a.tif", 10), F("b.tif", 20, 5), F("c.tif", 10)]));
        // A file that disappears is forgotten; if it comes back it starts over.
        Assert.Empty(tracker.Observe([F("a.tif", 10)]));
        Assert.Empty(tracker.Observe([F("a.tif", 10), F("b.tif", 20, 5)]));
    }

    [Fact]
    public void TheOutputFolderMustLieOutsideTheWatchedOneJudgedOnWholePathComponents()
    {
        string root = Path.Combine(Path.GetTempPath(), "dora-watch-paths");
        string input = Path.Combine(root, "in");
        Assert.Null(WatchFolder.Refusal(input, Path.Combine(root, "in_denoised")));     // shares a prefix, not a folder
        Assert.Null(WatchFolder.Refusal(input, Path.Combine(root, "out")));
        Assert.Null(WatchFolder.Refusal(input + Path.DirectorySeparatorChar, root + Path.DirectorySeparatorChar + "out"));
        Assert.NotNull(WatchFolder.Refusal(input, input));
        Assert.NotNull(WatchFolder.Refusal(input, input + Path.DirectorySeparatorChar));
        Assert.NotNull(WatchFolder.Refusal(input + Path.DirectorySeparatorChar, input));
        Assert.NotNull(WatchFolder.Refusal(input, Path.Combine(input, "out")));
        Assert.NotNull(WatchFolder.Refusal(input, Path.Combine(input, "a", "b")));
        Assert.NotNull(WatchFolder.Refusal(input, Path.Combine(root, "x", "..", "in", "out")));   // made canonical first
        // Case: ignored except on Linux, whose file systems are case-sensitive.
        Assert.Equal(OperatingSystem.IsLinux(), WatchFolder.Refusal(input, Path.Combine(root, "IN", "out")) is null);
    }

    [Fact]
    public void APublishedFileAppearsOnlyWhenCompleteAndAFailedOneLeavesNothing()
    {
        string dir = TestUtil.TempDirectory();
        try
        {
            string final = Path.Combine(dir, "a_denoised.tif");
            Assert.Equal(Path.Combine(dir, ".a_denoised.tif.dora-partial"), WatchFolder.TemporaryFor(final));

            // A reader polling the final name never sees it before the last byte is there.
            var bytes = Enumerable.Range(0, 64 * 1024).Select(i => (byte)i).ToArray();
            bool sawPartial = false, sawFinal = false;
            using var done = new ManualResetEventSlim();
            var reader = new Thread(() =>
            {
                while (!done.IsSet)
                {
                    try
                    {
                        if (!File.Exists(final)) continue;
                        sawFinal = true;
                        if (new FileInfo(final).Length != bytes.Length) sawPartial = true;
                    }
                    catch (IOException)
                    {
                    }
                }
            });
            reader.Start();
            WatchFolder.Publish(final, temporary =>
            {
                using var stream = new FileStream(temporary, FileMode.Create);
                for (int k = 0; k < 16; k++)
                {
                    stream.Write(bytes, k * 4096, 4096);
                    stream.Flush();
                    Thread.Sleep(2);
                }
            });
            Thread.Sleep(20);
            done.Set();
            reader.Join();
            Assert.True(sawFinal);
            Assert.False(sawPartial);
            Assert.Equal(bytes, File.ReadAllBytes(final));
            Assert.False(File.Exists(WatchFolder.TemporaryFor(final)));

            // A write that fails midway leaves neither the final name nor the temporary file.
            string broken = Path.Combine(dir, "b_denoised.tif");
            Assert.Throws<InvalidDataException>(() => WatchFolder.Publish(broken, temporary =>
            {
                File.WriteAllBytes(temporary, bytes[..100]);
                throw new InvalidDataException("the input stopped making sense");
            }));
            Assert.False(File.Exists(broken));
            Assert.False(File.Exists(WatchFolder.TemporaryFor(broken)));

            // An existing output is never overwritten, and a leftover temporary file is overwritten, never renamed in.
            File.WriteAllBytes(WatchFolder.TemporaryFor(broken), [1, 2, 3]);
            WatchFolder.Publish(broken, temporary => File.WriteAllBytes(temporary, [9]));
            Assert.Equal([(byte)9], File.ReadAllBytes(broken));
            Assert.Throws<IOException>(() => WatchFolder.Publish(broken, temporary => File.WriteAllBytes(temporary, [7])));
            Assert.Equal([(byte)9], File.ReadAllBytes(broken));
            Assert.False(File.Exists(WatchFolder.TemporaryFor(broken)));
            // Asked to replace (a report), the rename replaces the old file in one step.
            WatchFolder.Publish(broken, temporary => File.WriteAllBytes(temporary, [7]), replace: true);
            Assert.Equal([(byte)7], File.ReadAllBytes(broken));
            Assert.False(File.Exists(WatchFolder.TemporaryFor(broken)));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void LeftoversOfAKilledRunAreRemovedAndNeverTakenForOutputs()
    {
        string dir = TestUtil.TempDirectory();
        try
        {
            File.WriteAllText(Path.Combine(dir, ".a_denoised.tif.dora-partial"), "half a stack");
            File.WriteAllText(Path.Combine(dir, ".a_denoised_report.html.dora-partial"), "half a report");
            File.WriteAllText(Path.Combine(dir, "b_denoised.tif"), "a finished output");
            File.WriteAllText(Path.Combine(dir, "c.dora-partial"), "not ours: not hidden");
            Assert.Equal(2, WatchFolder.RemoveLeftovers(dir));
            Assert.Equal(["b_denoised.tif", "c.dora-partial"], Directory.GetFiles(dir).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static LoadedModel TinyModel()
    {
        var net = DenoisingNet.Create(new NetConfig(4, [1, 2, 1]), seed: 3);
        return new LoadedModel(net, new ModelInfo(net.Config, "2.0.0-bio", "a watch test model", DateTime.UnixEpoch));
    }

    [Fact]
    public void ARunDenoisesWhatIsFinishedLikeDenoiseSkipsWhatIsDoneAndRetriesNothingBroken()
    {
        string dir = TestUtil.TempDirectory();
        try
        {
            string input = Path.Combine(dir, "in"), output = Path.Combine(dir, "out");
            Directory.CreateDirectory(input);
            Directory.CreateDirectory(output);
            File.Copy(TestUtil.Fixture("imagej_calibrated_t3.tif"), Path.Combine(input, "Movie.TIF"));
            File.WriteAllBytes(Path.Combine(input, "plane.tif"), TiffCodec.Encode(SyntheticFluorescence.Generate(40, 32, seed: 4).Noisy, TiffSampleType.Float32));
            File.WriteAllText(Path.Combine(input, "broken.tif"), "not a TIFF");
            File.WriteAllText(Path.Combine(input, "copying.tif.part"), "half");
            File.WriteAllText(Path.Combine(output, ".Movie_denoised.tif.dora-partial"), "left by a killed run");
            var model = TinyModel();
            var lines = new List<string>();
            var request = new WatchRequest { Input = input, Output = output, Model = model, PollMilliseconds = 10, Once = true, Report = true };

            var summary = WatchFolder.Run(request, lines.Add);
            Assert.Equal(new WatchSummary(2, 0, 1), summary);
            Assert.Contains(lines, l => l.StartsWith("🧹 removed 1 unfinished output", StringComparison.Ordinal));
            Assert.Contains(lines, l => l.StartsWith("⚠️  broken.tif:", StringComparison.Ordinal));
            Assert.Equal(["Movie_denoised.tif", "Movie_denoised_report.html", "plane_denoised.tif", "plane_denoised_report.html"],
                         Directory.GetFiles(output).Select(Path.GetFileName).Order(StringComparer.Ordinal));

            // Each output is what `denoise` writes for the same file, byte for byte; the report names the final file.
            foreach (string name in new[] { "Movie.TIF", "plane.tif" })
            {
                string direct = Path.Combine(dir, name + ".direct.tif");
                Pipeline.Denoise(new DenoiseRequest { Input = Path.Combine(input, name), Output = direct, Model = model });
                string watched = WatchFolder.OutputFor(output, name);
                Assert.Equal(File.ReadAllBytes(direct), File.ReadAllBytes(watched));
                string report = File.ReadAllText(SaveTargets.ReportFor(watched));
                Assert.Contains($"Output {Path.GetFileName(watched)}: SHA-256 ", report);
                Assert.DoesNotContain(WatchFolder.PartialSuffix, report);
            }

            // A restart skips what is done and changes nothing.
            var before = File.ReadAllBytes(WatchFolder.OutputFor(output, "Movie.TIF"));
            Assert.Equal(new WatchSummary(0, 2, 1), WatchFolder.Run(request with { Report = false }));
            Assert.Equal(before, File.ReadAllBytes(WatchFolder.OutputFor(output, "Movie.TIF")));
            Assert.True(File.Exists(Path.Combine(input, "copying.tif.part")));   // inputs are never touched
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void AStaleReportIsReplacedByTheNewOutputsWhileOutputsAreNeverOverwritten()
    {
        string dir = TestUtil.TempDirectory();
        try
        {
            string input = Path.Combine(dir, "in"), output = Path.Combine(dir, "out");
            Directory.CreateDirectory(input);
            Directory.CreateDirectory(output);
            File.WriteAllBytes(Path.Combine(input, "plane.tif"), TiffCodec.Encode(SyntheticFluorescence.Generate(40, 32, seed: 6).Noisy, TiffSampleType.Float32));
            string report = SaveTargets.ReportFor(WatchFolder.OutputFor(output, "plane.tif"));
            File.WriteAllText(report, "a stale report: its output was deleted");
            var request = new WatchRequest { Input = input, Output = output, Model = TinyModel(), PollMilliseconds = 10, Once = true, Report = true };
            Assert.Equal(new WatchSummary(1, 0, 0), WatchFolder.Run(request));
            string written = File.ReadAllText(report);
            Assert.Contains("Output plane_denoised.tif: SHA-256 ", written);
            Assert.False(File.Exists(WatchFolder.TemporaryFor(report)));
            // The output itself is still never overwritten: a restart skips it and leaves both files as they are.
            var tiff = File.ReadAllBytes(WatchFolder.OutputFor(output, "plane.tif"));
            Assert.Equal(new WatchSummary(0, 1, 0), WatchFolder.Run(request));
            Assert.Equal(tiff, File.ReadAllBytes(WatchFolder.OutputFor(output, "plane.tif")));
            Assert.Equal(written, File.ReadAllText(report));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ARunRefusesItsMisuses()
    {
        string dir = TestUtil.TempDirectory();
        try
        {
            string input = Path.Combine(dir, "in");
            Directory.CreateDirectory(input);
            var model = TinyModel();
            Assert.Throws<ArgumentException>(() => WatchFolder.Run(new WatchRequest { Input = input, Output = Path.Combine(input, "out"), Model = model, Once = true }));
            Assert.Throws<ArgumentException>(() => WatchFolder.Run(new WatchRequest { Input = input, Output = input, Model = model, Once = true }));
            Assert.Throws<ArgumentException>(() => WatchFolder.Run(new WatchRequest { Input = Path.Combine(dir, "missing"), Output = Path.Combine(dir, "out"), Model = model, Once = true }));
            Assert.Throws<ArgumentException>(() => WatchFolder.Run(new WatchRequest { Input = input, Output = Path.Combine(dir, "out"), Model = model, Once = true, PollMilliseconds = 1 }));
            Assert.False(Directory.Exists(Path.Combine(input, "out")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void AStopMidFileLeavesNoOutputAndNoTemporaryFile()
    {
        string dir = TestUtil.TempDirectory();
        try
        {
            string input = Path.Combine(dir, "in"), output = Path.Combine(dir, "out");
            Directory.CreateDirectory(input);
            File.WriteAllBytes(Path.Combine(input, "big.tif"), TiffCodec.Encode(SyntheticFluorescence.Generate(256, 256, seed: 5).Noisy, TiffSampleType.Float32));
            using var stop = new CancellationTokenSource();
            var request = new WatchRequest { Input = input, Output = output, Model = TinyModel(), PollMilliseconds = 10 };
            // Cancel as soon as the temporary output exists, i.e. mid-file (or once the file is done, or after 30 s, so the
            // test can't hang whatever the timing).
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var watcher = new Thread(() =>
            {
                while (!stop.IsCancellationRequested)
                {
                    if (Directory.Exists(output) && (Directory.GetFiles(output).Length > 0 || clock.Elapsed.TotalSeconds > 30)) stop.Cancel();
                    Thread.Sleep(1);
                }
            });
            watcher.Start();
            var summary = WatchFolder.Run(request with { Output = output }, null, stop.Token);
            stop.Cancel();
            watcher.Join();
            Assert.True(summary.Denoised <= 1);
            var files = Directory.GetFiles(output).Select(Path.GetFileName).ToList();
            Assert.DoesNotContain(files, f => f!.EndsWith(WatchFolder.PartialSuffix, StringComparison.Ordinal));
            // Either the stop landed mid-file (nothing published) or after it (the whole output published).
            Assert.True(files.Count == 0 || (files.Count == 1 && summary.Denoised == 1));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
