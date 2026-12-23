using System.Text;
using Doryn.Automation.Planning;
using Doryn.Model;

namespace Doryn.PostHorizon.W1D_LossMask;

/// <summary>
/// EXPERIMENTAL (ph/README.md). The decoder's schema-mask loop, <c>Generator.Generate</c> under
/// <see cref="GenerationRequest.Schema"/> (B-16), replayed on a gold output with the sampler replaced by the gold
/// byte: no model runs. Each turn asks <see cref="PlanGrammar.ForcedRun"/> for the run of forced bytes, at most
/// <see cref="Generator.PrefillRows"/> at a time, as the decoder does; when it is empty, <see cref="PlanGrammar.FillMask"/>
/// gives the sampler its choice, and the gold byte must be one of two or more allowed. A byte is forced when the run
/// wrote it. This is the reference <see cref="LossMaskIntegrity"/> checks a loss mask against: it shares no code with
/// <see cref="SchemaForcedMaskBuilder"/>'s stepping (which asks <see cref="PlanGrammar.Only"/> one byte at a time).
/// </summary>
public static class DecoderReplay
{
    /// <summary>Per byte of <paramref name="output"/>: whether the decoder wrote it as a forced byte. Refuses an output it couldn't write.</summary>
    public static bool[] Forced(string output, RequestView view, int budget, PlanSchema? schema = null)
    {
        var gold = Encoding.UTF8.GetBytes(output);
        var plan = new PlanGrammar(schema ?? SchemaForcedMaskBuilder.Schema, view.Version == RequestView.Raw ? null : view.Registers);
        Span<byte> run = stackalloc byte[Generator.PrefillRows];
        Span<bool> mask = stackalloc bool[256];
        var forced = new bool[gold.Length];
        int made = 0;
        while (made < budget && !plan.IsComplete)
        {
            if (made >= gold.Length) throw new InvalidDataException($"the decoder would go on after the output's {gold.Length} bytes");
            int left = budget - made;
            int n = plan.ForcedRun(left, run);
            if (n == 0)
            {
                plan.FillMask(left, mask);
                int allowed = 0;
                foreach (bool a in mask) if (a) allowed++;
                if (!mask[gold[made]]) throw new InvalidDataException($"byte {made} (0x{gold[made]:X2}) isn't one the decoder's mask allows");
                if (allowed < 2) throw new InvalidDataException($"byte {made}: the mask allows {allowed} bytes and the forced run is empty");
                plan.Accept(gold[made++]);
                continue;
            }
            for (int i = 0; i < n && !plan.IsComplete; i++)
            {
                if (made >= gold.Length || run[i] != gold[made])
                    throw new InvalidDataException($"byte {made}: the decoder forces 0x{run[i]:X2}, and the output differs");
                forced[made] = true;
                plan.Accept(gold[made++]);
            }
        }
        if (!plan.IsComplete || made != gold.Length)
            throw new InvalidDataException($"the decoder stops after {made} of the output's {gold.Length} bytes, its plan {(plan.IsComplete ? "complete" : "unfinished")}");
        return forced;
    }
}
