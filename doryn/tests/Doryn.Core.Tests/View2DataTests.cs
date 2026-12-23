using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Training;
using Xunit;

namespace Doryn.Tests;

/// <summary>
/// Request view 2 on the data (PATHWAY §12, 2026-12-21, Tier 2), and the pin that view 1 doesn't move. Training and
/// validation only: T2b's splits as Pass 2 keeps them in memory, and Pass 2's; the test splits are never read.
/// </summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class View2DataTests(Pass2Fixture f) : IClassFixture<Pass2Fixture>
{
    /// <summary>
    /// SHA-256 over each request's view-1 text and every register's start, length, type and compact value, in the
    /// splits' order: what the view-1 pin hashes.
    /// </summary>
    internal static (int Requests, string Sha256) ViewOneHash(IEnumerable<Example> examples)
    {
        var sb = new StringBuilder();
        int n = 0;
        foreach (var e in examples)
        {
            var v = RequestView.Of(e.Request, 1);
            sb.Append(JsonValues.ToCompact(JsonValue.Create(v.Text))).Append('\n');
            foreach (var r in v.Registers)
                sb.Append(CultureInfo.InvariantCulture, $"{r.Start} {r.Length} {r.Type} {JsonValues.ToCompact(r.Value)}\n");
            sb.Append('\n');
            n++;
        }
        return (n, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant());
    }

    /// <summary>
    /// W1E's item 8, pinned before request view 2 was wired in (W2B, 2026-12-23) from the unchanged code: view 1's text
    /// and registers over every training and validation request of T2b's data and Pass 2's. View 2 must not move them.
    /// </summary>
    [Fact]
    public void ViewOneIsPinnedOverEveryTrainingAndValidationRequest()
    {
        var t2b = ViewOneHash(f.Set.T2b.Train.Concat(f.Set.T2b.Validation));
        var pass2 = ViewOneHash(f.Data.Train.Concat(f.Data.Validation));
        Assert.Equal((17_380, "b537d0ce8db158d0358f32d88246a5351c2ff7747b9ba66afb4e937c1dfd5944"), t2b);
        Assert.Equal((26_840, "631ed9c046967275911968dfd422d369ac7d1f118fbb5d0593b569dd9722552d"), pass2);
    }
}
