using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using DoraBio.Core.Data;
using DoraBio.Core.IO;
using DoraBio.Core.Nn;
using DoraBio.Core.Training;
using Xunit;

namespace DoraBio.Core.Tests;

/// <summary>
/// Brick 53, part 1: the report's Methods paragraph. It states only recorded facts, the same way every time, in any
/// culture, without paths, quality claims or citations, and quotes a model's training settings only from its record.
/// </summary>
[Trait(Bricks.Trait, Bricks.PilotIo)]
public class MethodsTextTests
{
    private const string V = "2.0.0-bio+0123456789abcdef0123456789abcdef01234567";
    private static readonly string InSha = new('a', 64), OutSha = new('b', 64);
    private static readonly string H1 = "sha256:" + new string('1', 64), H2 = "sha256:" + new string('2', 64);

    // Real provenance texts, copied from weights files: the bundled model (no training record), and brick 48's routed pair.
    private const string Bundled = "Noise2Void on 10 SYNTHETIC 256px fluorescence-like frames (dora-bio synth --seed 1); clean images used " +
        "only to score validation; best epoch 25; val loss 0.01039; val PSNR 28.67 dB (+8.11 dB over noisy)";
    private const string Independent = "Noise2Void on deepbacs-mreb training split, noisy images only: brick 48 E2@0.995 seed 2028; trained by DORA " +
        "2.0.0-bio+6bd2c05c501968c06fb8705342f4e9ef23960865: Noise2Void, route auto, up to 30 epochs × 50 steps × batch 16 @ 64px, lr 0.001, " +
        "mask ratio 0.02, weight average (EMA) decay 0.995, bias-corrected, Dihedral augmentation, seed 2028; data sha256:cf9a9a0dea33cb5a " +
        "(30 images); 30 of 30 images, routed (Q20): images whose noise check says independent; U-Net under Q2's rule C (N2V2's: no residual, " +
        "no top skip); last epoch 30; val loss 0.00622";
    private const string Correlated = "Noise2Void on FMD raw training frames, 4 per FOV: brick 48 E2@0.995 seed 2028; trained by DORA " +
        "2.0.0-bio+6bd2c05c501968c06fb8705342f4e9ef23960865: Noise2Void, route auto, up to 30 epochs × 50 steps × batch 16 @ 64px, lr 0.001, " +
        "mask ratio 0.02, weight average (EMA) decay 0.995, bias-corrected, Dihedral augmentation, seed 2028; data sha256:e40c2d4561a73af0 " +
        "(912 images); 228 of 912 images, routed (Q20): images whose noise check says correlated; structured blind spots (diamond-2); best " +
        "epoch 30; val loss 0.01267; val PSNR 25.89 dB (+6.05 dB over noisy)";
    private const string TrainedBy = "it was trained by DORA 2.0.0-bio+6bd2c05c501968c06fb8705342f4e9ef23960865 with the recorded settings " +
        "\"Noise2Void, route auto, up to 30 epochs × 50 steps × batch 16 @ 64px, lr 0.001, mask ratio 0.02, weight average (EMA) decay 0.995, " +
        "bias-corrected, Dihedral augmentation, seed 2028; data sha256:";

    private static MethodsFacts BundledFacts() => new()
    {
        Version = V, InputName = "sample.tif", InputSha256 = InSha, OutputName = "sample_denoised.tif", OutputSha256 = OutSha,
        Planes = 1, Width = 256, Height = 256, Layout = "single plane",
        Networks = [new MethodsNetwork(NetConfig.Default, H1, Bundled)], TileCore = 128,
    };

    private static MethodsFacts RoutedStackFacts() => new()
    {
        Version = V, InputName = "cells.tif", InputSha256 = InSha, OutputName = "cells_denoised.tif", OutputSha256 = OutSha,
        Planes = 40, Width = 512, Height = 512, Layout = "T=40",
        Networks = [new MethodsNetwork(NetConfig.N2v2(NetConfig.UNet()), H1, Independent), new MethodsNetwork(NetConfig.Default, H2, Correlated)],
        Routing = new RoutingDecision(false, 2, 9), TileCore = 128,
    };

    private const string BundledText =
        "The input sample.tif (one plane of 256 × 256 pixels) was denoised with DORA " + V + ", one plane at a time. One network was given: " +
        "a dilated CNN (7 layers × 24 features, dilations 1-2-4-8-4-2-1, receptive field 45 px), with a global residual, content hash " + "sha256:" +
        "1111111111111111111111111111111111111111111111111111111111111111; its training settings are not recorded in the model file. No noise " +
        "check chose between networks: every plane was denoised by this one. Inference ran in tiles with a 128 px core and a 22 px margin (the " +
        "receptive radius of the network used, clipped at the image edge), which gives exactly the result of whole-image inference. Input " +
        "sample.tif: SHA-256 aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa. Output sample_denoised.tif: SHA-256 " +
        "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb.";

    private static readonly string RoutedStackText =
        "The input cells.tif (40 planes of 512 × 512 pixels, T=40) was denoised with DORA " + V + ", one plane at a time. Two networks were " +
        "given. For planes whose noise DORA's noise check judges independent between pixels: a U-Net (depth 2, 16→32→64 features, receptive " +
        "field up to 55 px), without a global residual and without a top skip, content hash " + H1 + "; " + TrainedBy + "cf9a9a0dea33cb5a " +
        "(30 images)\" and the recorded routing \"routed (Q20): images whose noise check says independent\". For planes whose noise it judges " +
        "correlated between neighbouring pixels: a dilated CNN (7 layers × 24 features, dilations 1-2-4-8-4-2-1, receptive field 45 px), with " +
        "a global residual, content hash " + H2 + "; " + TrainedBy + "e40c2d4561a73af0 (912 images)\" and the recorded routing \"routed (Q20): " +
        "images whose noise check says correlated; structured blind spots (diamond-2)\". DORA's noise check sampled 9 of the 40 planes and " +
        "judged 2 of them correlated, so every plane was denoised by the first network. Inference ran in tiles with a 128 px core and a 28 px " +
        "margin (the receptive radius of the network used, rounded up to a multiple of 4, clipped at the image edge), which gives exactly the " +
        "result of whole-image inference. Input cells.tif: SHA-256 " + InSha + ". Output cells_denoised.tif: SHA-256 " + OutSha + ".";

    [Fact]
    public void TheBundledModelAloneGetsTheExpectedParagraph() => Assert.Equal(BundledText, MethodsText.Compose(BundledFacts()));

    [Fact]
    public void ARoutedStackNamesBothNetworksTheirRecordsAndTheStackDecision() =>
        Assert.Equal(RoutedStackText, MethodsText.Compose(RoutedStackFacts()));

    [Fact]
    public void ASingleRoutedImageSaysWhatTheCheckJudgedNeverOneOfOne()
    {
        var facts = RoutedStackFacts() with
        {
            InputName = "fov.tif", OutputName = "fov_denoised.tif", Planes = 1, Layout = "single plane",
            Routing = new RoutingDecision(true, 1, 1), Vst = true,
        };
        string text = MethodsText.Compose(facts);
        Assert.StartsWith($"The input fov.tif (one plane of 512 × 512 pixels) was denoised with DORA {V}, one plane at a time. Two networks", text);
        Assert.Contains(" DORA's noise check judged this image's noise correlated between neighbouring pixels, so the second network " +
                        "denoised it. Inference ran in tiles with a 128 px core and a 22 px margin (the receptive radius of the network used, " +
                        "clipped at the image edge), which gives exactly the result of whole-image inference, and the networks were applied " +
                        "to variance-stabilized intensities. Input fov.tif:", text);
        Assert.DoesNotContain("1 of", text);
        Assert.Contains("judged this image's noise independent between pixels, so the first network denoised it.",
                        MethodsText.Compose(facts with { Routing = new RoutingDecision(false, 0, 1) }));
    }

    [Fact]
    public void AThreeFrameNetworkSaysItsWindowAndAxis()
    {
        const string provenance = "Noise2Void on /home/someone/data/movie.tif, frames 0-4; trained by DORA " + V + ": Noise2Void, route off, " +
            "up to 30 epochs × 50 steps × batch 16 @ 64px, lr 0.001, mask ratio 0.02, Dihedral augmentation, seed 7; data " +
            "sha256:0011223344556677 (5 images); best epoch 12";
        var facts = new MethodsFacts
        {
            Version = V, InputName = "movie.tif", InputSha256 = InSha, OutputName = "movie_denoised.tif", OutputSha256 = OutSha,
            Planes = 5, Width = 64, Height = 48, Layout = "T=5", WindowAxis = 'T',
            Networks = [new MethodsNetwork(NetConfig.UNet() with { InputFrames = 3 }, H1, provenance)], TileCore = 100,
        };
        Assert.Equal(
            "The input movie.tif (5 planes of 64 × 48 pixels, T=5) was denoised with DORA " + V + ", with a 3-frame window along T (each " +
            "plane with its neighbours). One network was given: a U-Net (depth 2, 16→32→64 features, receptive field up to 55 px), with a " +
            "global residual, content hash " + H1 + "; it was trained by DORA " + V + " with the recorded settings \"Noise2Void, route off, up " +
            "to 30 epochs × 50 steps × batch 16 @ 64px, lr 0.001, mask ratio 0.02, Dihedral augmentation, seed 7; data sha256:0011223344556677 " +
            "(5 images)\". No noise check chose between networks: every plane was denoised by this one. Inference ran in tiles with a 100 px " +
            "core and a 28 px margin (the receptive radius of the network used, rounded up to a multiple of 4, clipped at the image edge), " +
            "which gives exactly the result of whole-image inference. Input movie.tif: SHA-256 " + InSha + ". Output movie_denoised.tif: " +
            "SHA-256 " + OutSha + ".",
            MethodsText.Compose(facts));
        // The free-text description before the record can hold a path or a name: never quoted.
        Assert.DoesNotContain("/home/someone", MethodsText.Compose(facts));
        // A requested core is rounded up to the U-Net's alignment, as the run does.
        Assert.Contains("a 104 px core", MethodsText.Compose(facts with { TileCore = 101 }));
    }

    [Fact]
    public void ASkipCentreNetworkSaysThePlaneIsNotAnInput()
    {
        var facts = BundledFacts() with
        {
            Planes = 6, Layout = "T=6", WindowAxis = 'T', Networks = [new MethodsNetwork(NetConfig.SkipCentre(NetConfig.Default), H1, Bundled)],
        };
        string text = MethodsText.Compose(facts);
        Assert.Contains("denoised with DORA " + V + ", from each plane's two neighbours along T (skip-centre: the plane itself is not a network input).", text);
        Assert.Contains("with the neighbours' mean as its residual base", text);
    }

    [Fact]
    public void ASupervisedModelAloneIsDescribedByItsRecordWithoutRouting()
    {
        const string provenance = "Supervised on noisy/clean pairs in /srv/lab/pairs; trained by DORA " + V + ": Supervised, route off, up to " +
            "30 epochs × 50 steps × batch 16 @ 64px, lr 0.001, mask ratio 0.02, Dihedral augmentation, seed 2026; data sha256:aabbccddeeff0011 " +
            "(40 images); best epoch 21";
        string text = MethodsText.Compose(BundledFacts() with { Networks = [new MethodsNetwork(NetConfig.Default, H1, provenance)] });
        Assert.Contains("; it was trained by DORA " + V + " with the recorded settings \"Supervised, route off, up to 30 epochs × 50 steps × " +
                        "batch 16 @ 64px, lr 0.001, mask ratio 0.02, Dihedral augmentation, seed 2026; data sha256:aabbccddeeff0011 (40 images)\". " +
                        "No noise check chose between networks: every plane was denoised by this one.", text);
        Assert.DoesNotContain("recorded routing", text);
        Assert.DoesNotContain("/srv/lab", text);
    }

    [Fact]
    public void OnlyFileNamesReachTheTextWhateverPathsTheCallerPasses()
    {
        foreach (var (input, output) in new[]
                 {
                     ("/home/lab/secret-project/cells.tif", "/srv/out/cells_denoised.tif"),
                     (@"C:\Users\pi\Grant 2027\cells.tif", @"D:\out\cells_denoised.tif"),
                     ("nested/folder/cells.tif", "out/cells_denoised.tif"),
                 })
        {
            string text = MethodsText.Compose(BundledFacts() with { InputName = input, OutputName = output });
            Assert.Equal(MethodsText.Compose(BundledFacts() with { InputName = "cells.tif", OutputName = "cells_denoised.tif" }), text);
            Assert.DoesNotContain('/', text.Replace("1-2-4-8-4-2-1", ""));
            Assert.DoesNotContain('\\', text);
        }
    }

    [Fact]
    public void TheTextIsTheSameInEveryCultureAndOnEveryCall()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            foreach (var facts in new[] { BundledFacts(), RoutedStackFacts() })
            {
                CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
                string expected = MethodsText.Compose(facts);
                Assert.Equal(expected, MethodsText.Compose(facts));
                foreach (string name in new[] { "de-DE", "ja-JP", "ar-SA", "fr-CH" })
                {
                    CultureInfo.CurrentCulture = new CultureInfo(name);
                    Assert.Equal(expected, MethodsText.Compose(facts));
                }
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void TheTextIsOnePlainParagraphWithoutLinksOrCitations()
    {
        foreach (var facts in new[] { BundledFacts(), RoutedStackFacts() })
        {
            string text = MethodsText.Compose(facts);
            Assert.DoesNotContain('\n', text);
            Assert.DoesNotContain('\r', text);
            Assert.DoesNotContain('<', text);
            Assert.DoesNotContain("http", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("doi", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("et al", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotMatch(@"\d{4}-\d{2}-\d{2}", text);     // no date
            Assert.DoesNotContain("  ", text);
        }
    }

    [Fact]
    public void ChangingOneFactChangesOnlyItsOwnSentence()
    {
        var baseFacts = RoutedStackFacts();
        string baseText = MethodsText.Compose(baseFacts);
        // (the change, the one sentence it may touch: its opening words)
        var cases = new (MethodsFacts Facts, string Sentence)[]
        {
            (baseFacts with { InputSha256 = new string('c', 64) }, "Input cells.tif:"),
            (baseFacts with { OutputSha256 = new string('d', 64) }, "Output cells_denoised.tif:"),
            (baseFacts with { TileCore = 256 }, "Inference ran"),
            (baseFacts with { Vst = true }, "Inference ran"),
            (baseFacts with { Routing = new RoutingDecision(false, 4, 9) }, "DORA's noise check"),
            (baseFacts with { Version = "2.0.0-bio+ffff" }, "The input"),
            (baseFacts with { Networks = [baseFacts.Networks[0] with { ContentHash = H2 }, baseFacts.Networks[1]] }, "For planes whose noise DORA's"),
        };
        var before = Sentences(baseText);
        foreach (var (facts, sentence) in cases)
        {
            var after = Sentences(MethodsText.Compose(facts));
            Assert.Equal(before.Count, after.Count);
            var changed = Enumerable.Range(0, before.Count).Where(k => before[k] != after[k]).ToList();
            Assert.Single(changed);
            Assert.StartsWith(sentence, after[changed[0]]);
        }
    }

    // Sentences end with ". " followed by a capital; the quoted settings hold "0.001" and "; " but never that.
    private static List<string> Sentences(string text) => Regex.Split(text, @"(?<=\.) (?=[A-Z])").ToList();

    [Fact]
    public void TheTrainingRecordIsFoundOnlyWhenComplete()
    {
        Assert.Null(MethodsText.TrainingRecord(Bundled));
        Assert.Null(MethodsText.TrainingRecord("trained by DORA 2.0.0-bio: Noise2Void, route auto, seed 1"));   // no data fingerprint
        var (version, settings) = MethodsText.TrainingRecord(Independent)!.Value;
        Assert.Equal("2.0.0-bio+6bd2c05c501968c06fb8705342f4e9ef23960865", version);
        Assert.StartsWith("Noise2Void, route auto,", settings);
        Assert.EndsWith("data sha256:cf9a9a0dea33cb5a (30 images)", settings);
        Assert.Equal("routed (Q20): images whose noise check says independent", MethodsText.RoutedClause(Independent));
        Assert.Equal("routed (Q20): images whose noise check says correlated; structured blind spots (diamond-2)", MethodsText.RoutedClause(Correlated));
        Assert.Null(MethodsText.RoutedClause(Bundled));
    }

    [Fact]
    public void TheTrainingRecordPipelineWritesIsTheOneQuoted()
    {
        // The record as Pipeline writes it today, so a change to its wording can't silently empty the paragraph's quote.
        var images = new List<ImagePair> { new(new GrayImage(8, 8), null, "g", "a") };
        string record = Pipeline.TrainingRecord(new TrainerConfig { Seed = 5 }, "off", images);
        var parsed = MethodsText.TrainingRecord("description; " + record + "; best epoch 3");
        Assert.NotNull(parsed);
        Assert.Equal(Pipeline.Version, parsed.Value.Version);
        Assert.EndsWith("(1 images)", parsed.Value.Settings);
        Assert.Contains("seed 5", parsed.Value.Settings);
    }

    [Fact]
    public void TheReportCarriesTheParagraphEncodedAndBuiltFromTheRun()
    {
        string dir = TestUtil.TempDirectory();
        try
        {
            string input = Path.Combine(dir, "WT_GFP&RFP_#2.tif"), output = Path.Combine(dir, "out.tif"), report = Path.Combine(dir, "r.html");
            File.Copy(TestUtil.Fixture("imagej_calibrated_t3.tif"), input);
            var net = DenoisingNet.Create(new NetConfig(4, [1, 1]), seed: 3);
            var second = DenoisingNet.Create(new NetConfig(4, [1, 2]), seed: 4);
            var model = new LoadedModel(net, new ModelInfo(net.Config, "2.0.0-bio", "a test model in " + dir, DateTime.UnixEpoch));
            var other = new LoadedModel(second, new ModelInfo(second.Config, "2.0.0-bio", "a second test model", DateTime.UnixEpoch));

            var outcome = Pipeline.Denoise(new DenoiseRequest { Input = input, Output = output, Model = model, Report = report, TileCore = 16 });
            string paragraph = Paragraph(File.ReadAllText(report));
            string inSha = Sha(input), outSha = Sha(output);
            Assert.Equal(MethodsText.Compose(MethodsFacts.From(outcome.Report!, inSha, outSha)), paragraph);
            Assert.Null(outcome.Report!.Routing);
            Assert.Contains("The input WT_GFP&RFP_#2.tif (3 planes of ", paragraph);
            Assert.Contains("T=3", paragraph);
            Assert.Contains(WeightsFile.ContentHash(net), paragraph);
            Assert.Contains($"Input WT_GFP&RFP_#2.tif: SHA-256 {inSha}. Output out.tif: SHA-256 {outSha}.", paragraph);
            Assert.Contains("a 16 px core and a 2 px margin", paragraph);
            Assert.DoesNotContain(dir, paragraph);

            // With a second network the stack's one decision is stated: every plane of a 3-plane stack sampled.
            outcome = Pipeline.Denoise(new DenoiseRequest
            {
                Input = input, Output = output, Model = model, CorrelatedModel = other, Report = report, TileCore = 16,
            });
            var routing = outcome.Report!.Routing!;
            Assert.Equal(3, routing.Sampled);
            Assert.Equal(outcome.CorrelatedPlanes == 3, routing.Correlated);
            paragraph = Paragraph(File.ReadAllText(report));
            Assert.Contains($"DORA's noise check sampled 3 of the 3 planes and judged {routing.Flagged} of them correlated", paragraph);
            Assert.Contains(WeightsFile.ContentHash(second), paragraph);
            Assert.Equal(MethodsText.Compose(MethodsFacts.From(outcome.Report, Sha(input), Sha(output))), paragraph);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ASingleImageReportRecordsItsOwnCheck()
    {
        string dir = TestUtil.TempDirectory();
        try
        {
            string input = Path.Combine(dir, "one.tif"), output = Path.Combine(dir, "one_out.tif"), report = Path.Combine(dir, "r.html");
            var image = SyntheticFluorescence.Generate(40, 40, seed: 9).Noisy;
            File.WriteAllBytes(input, TiffCodec.Encode(image, TiffSampleType.Float32));
            var net = DenoisingNet.Create(new NetConfig(4, [1, 1]), seed: 3);
            var model = new LoadedModel(net, new ModelInfo(net.Config, "2.0.0-bio", "main", DateTime.UnixEpoch));
            var other = new LoadedModel(DenoisingNet.Create(new NetConfig(4, [1, 2]), seed: 4), new ModelInfo(new NetConfig(4, [1, 2]), "2.0.0-bio", "second", DateTime.UnixEpoch));
            var outcome = Pipeline.Denoise(new DenoiseRequest { Input = input, Output = output, Model = model, CorrelatedModel = other, Report = report });
            Assert.Equal(1, outcome.Report!.Routing!.Sampled);
            string paragraph = Paragraph(File.ReadAllText(report));
            Assert.Contains("DORA's noise check judged this image's noise ", paragraph);
            Assert.DoesNotContain("1 of", paragraph);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static string Paragraph(string html)
    {
        var m = Regex.Match(html, "<p id=\"methods\" class=\"methods\">([^<]*)</p>");
        Assert.True(m.Success, "the report has no Methods paragraph");
        return WebUtility.HtmlDecode(m.Groups[1].Value);
    }

    private static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
}
