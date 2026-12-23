using System.Globalization;
using System.Text;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Automation.Workflows;
using Doryn.IO;
using Doryn.PostHorizon.W0_Seam;
using Doryn.Training;

namespace Doryn.PostHorizon.W1E_View2AndEval;

/// <summary>What R5, R6 and R7 do to a set of requests: how many each changes, and how many view 2 reads as view 1 does.</summary>
public sealed record RuleCounts(int Requests, int R5, int R6, int R7, int Changed, int SameAsView1, int Restored, int Registers1, int Registers2,
                                int Capped);

/// <summary>The math.eval reading: P requests whose gold has a math.eval step, those whose expression is in the request,
/// and of those, the ones whose expression is one R6 register exactly, which view 2's gold reads whole.</summary>
public sealed record EvalCounts(int MathEval, int ExpressionInRequest, int CapturedWhole, int ScaleForm);

/// <summary>
/// EXPERIMENTAL (ph/README.md). The brick's two results files, composed from measurements only, and the one place that
/// writes them (new files only, through <see cref="AtomicFile"/>). Every number is a dated measurement on Pass 2's
/// training or validation data, read through <c>PhData</c>; none is an accuracy of a model.
/// </summary>
public static class Reports
{
    /// <summary>The date the runs were made, fixed: no clock decides anything here.</summary>
    public const string Date = "2026-12-23";

    public const string View2File = "view2_run1.md", SplitAuditFile = "split_audit_run1.md";

    /// <summary>R5, R6 and R7 on <paramref name="examples"/>: each counts the requests with at least one register of its kind.</summary>
    public static RuleCounts Rules(IEnumerable<Example> examples)
    {
        int n = 0, r5 = 0, r6 = 0, r7 = 0, changed = 0, same = 0, restored = 0, regs1 = 0, regs2 = 0, capped = 0;
        foreach (var e in examples)
        {
            n++;
            var v2 = View2Extractor.Of(e.Request);
            var v1 = RequestView.Of(e.Request, 1);
            bool five = v2.Registers.Any(r => r.Kind == V2Kind.Separator), six = v2.Registers.Any(r => r.Kind == V2Kind.Run),
                 seven = v2.Registers.Any(r => r.Kind == V2Kind.List);
            if (five) r5++;
            if (six) r6++;
            if (seven) r7++;
            if (v2.Text != v1.Text) changed++;
            if (SameAsView1(v1, v2)) same++;
            if (v2.Restore() == e.Request) restored++;
            if (View2Extractor.Merge(e.Request, View2Extractor.Scan(e.Request)).Count > View2Extractor.MaxRegisters) capped++;
            regs1 += v1.Registers.Count;
            regs2 += v2.Registers.Count;
        }
        return new RuleCounts(n, r5, r6, r7, changed, same, restored, regs1, regs2, capped);
    }

    /// <summary>Whether view 2 reads the request exactly as view 1: the same text and the same registers (span, type, value).</summary>
    public static bool SameAsView1(RequestView v1, View2 v2) =>
        v1.Text == v2.Text && v1.Registers.Count == v2.Registers.Count
        && v1.Registers.Zip(v2.Registers).All(p => p.First.Start == p.Second.Start && p.First.Length == p.Second.Length
            && p.First.Type == p.Second.Type && JsonValues.DeepEquals(p.First.Value, p.Second.Value));

    /// <summary>The math.eval reading on P examples.</summary>
    public static EvalCounts Eval(PhData data, IEnumerable<Example> examples)
    {
        int evals = 0, inRequest = 0, whole = 0, scale = 0;
        foreach (var e in examples.Where(e => e.Category == Category.P))
        {
            var steps = (System.Text.Json.Nodes.JsonArray)((System.Text.Json.Nodes.JsonObject)JsonValues.Parse(e.Output)!)["steps"]!;
            if (!steps.Any(s => s!["action"]!.GetValue<string>().StartsWith("math.eval@", StringComparison.Ordinal))) continue;
            evals++;
            if (e.Values.Where(v => v.Slot == "expr").ToList() is not [var expr]) { scale++; continue; }
            inRequest++;
            var view = View2Extractor.Of(e.Request);
            var run = view.Registers.Where(r => r.Kind == V2Kind.Run && r.Start == expr.Start && r.Length == expr.Length).ToList();
            if (run is [var r] && View2Data.GoldOf(data, e).Contains($"\"expr\":\"{{{{ inputs.{r.Input} }}}}\"", StringComparison.Ordinal)) whole++;
        }
        return new EvalCounts(evals, inRequest, whole, scale);
    }

    /// <summary>Gold plans in views 0, 1 and 2 that the verifier accepts, and view-2 gold plans that run to the expected output.</summary>
    public static (int Plans, int View0, int View1, int View2, int Ran) Gold(PhData data, IEnumerable<Example> examples)
    {
        var registry = ActionRegistry.Default();
        var validator = new WorkflowValidator(registry);
        var executor = new WorkflowExecutor(registry);
        int n = 0, a0 = 0, a1 = 0, a2 = 0, ran = 0;
        foreach (var e in examples.Where(e => e.Category == Category.P))
        {
            n++;
            var v2 = View2Extractor.Of(e.Request);
            string gold2 = View2Data.GoldOf(data, e);
            if (SMatrixPlanVerifier.Verify(data.InView(e, 0).Output, [], registry).Ok) a0++;
            if (SMatrixPlanVerifier.Verify(data.InView(e, 1).Output, SMatrixPlanVerifier.Declare(RequestView.Of(e.Request, 1)), registry).Ok) a1++;
            if (SMatrixPlanVerifier.Verify(gold2, SMatrixPlanVerifier.Declare(v2), registry).Ok) a2++;
            var run = View2Data.Run(gold2, v2, validator, executor);
            if (run.Ok && JsonValues.DeepEquals(run.Output, e.ExpectedOutput)) ran++;
        }
        return (n, a0, a1, a2, ran);
    }

    private static string N(int x) => x.ToString("N0", CultureInfo.InvariantCulture);

    private static string F(double x) => Math.Round(x, 4, MidpointRounding.AwayFromZero).ToString("0.0000", CultureInfo.InvariantCulture);

    /// <summary>results/view2_run1.md.</summary>
    public static string View2Run(PhData data)
    {
        var p = data.Validation.Where(e => e.Category == Category.P).ToList();
        var sb = new StringBuilder();
        sb.AppendLine("# W1E_View2AndEval: request view 2, run 1").AppendLine();
        sb.AppendLine($"Dated measurement, {Date}, on Pass 2's validation split (and its training split where named), read through");
        sb.AppendLine("W0_Seam's `PhData`. Nothing here is an accuracy of a model: no model was trained or decoded. The readings fixed");
        sb.AppendLine("before the run are in `PR_NOTES.md`.").AppendLine();
        sb.AppendLine("## What R5, R6 and R7 each change").AppendLine();
        sb.AppendLine("A rule changes a request when view 2 holds at least one register of its kind. \"Changed\" counts requests whose");
        sb.AppendLine("view-2 text differs from view 1's; \"as view 1\" counts requests whose text and registers (span, type, value) are view 1's.").AppendLine();
        sb.AppendLine("| set | requests | R5 (separator) | R6 (run) | R7 (list) | changed | as view 1 | restored byte for byte | registers v1 → v2 | over the cap before it |");
        sb.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
        void Row(string name, IEnumerable<Example> set)
        {
            var c = Rules(set);
            sb.AppendLine($"| {name} | {N(c.Requests)} | {N(c.R5)} | {N(c.R6)} | {N(c.R7)} | {N(c.Changed)} | {N(c.SameAsView1)} | {N(c.Restored)} | {N(c.Registers1)} → {N(c.Registers2)} | {N(c.Capped)} |");
        }
        Row("validation P", p);
        foreach (var cat in new[] { Category.U, Category.O, Category.K })
            Row($"validation {cat}", data.Validation.Where(e => e.Category == cat));
        Row("validation, all", data.Validation);
        Row("training, all", data.Train);
        sb.AppendLine();
        var ev = Eval(data, p);
        sb.AppendLine("## math.eval").AppendLine();
        sb.AppendLine($"- validation P requests whose gold plan has a math.eval step: **{N(ev.MathEval)}** of {N(p.Count)}.");
        sb.AppendLine($"- of those, the gold expression is in the request (an `expr` slot): {N(ev.ExpressionInRequest)}; captured whole as one R6");
        sb.AppendLine($"  register, which the view-2 gold's `expr` reads whole: **{N(ev.CapturedWhole)} of {N(ev.ExpressionInRequest)}**.");
        sb.AppendLine($"- the other {N(ev.ScaleForm)} are the scale form (\"total * k\"): the expression is not in the request, only k is, so");
        sb.AppendLine("  no register can capture it; G1 lets the gold write it out under view 2 as under view 1.").AppendLine();
        var gold = Gold(data, p);
        int agreeTrain = data.Train.Count(e => View2Data.Disagreement(e, View2Extractor.Of(e.Request), data.Sources.Separators) is null);
        int agreeVal = data.Validation.Count(e => View2Data.Disagreement(e, View2Extractor.Of(e.Request), data.Sources.Separators) is null);
        sb.AppendLine("## Gold in view 2, and the verifier").AppendLine();
        sb.AppendLine($"- view 2's registers agree with the generator's annotations (the view-2 analogue of gate 6's check): training");
        sb.AppendLine($"  {N(agreeTrain)} of {N(data.Train.Count)}, validation {N(agreeVal)} of {N(data.Validation.Count)}.");
        sb.AppendLine($"- validation P gold plans built in view 2 from view 1's gold and the annotations: {N(gold.Plans)}; run by the");
        sb.AppendLine($"  executor on view 2's register values to the example's expected output: {N(gold.Ran)} of {N(gold.Plans)}.");
        sb.AppendLine($"- `SMatrixPlanVerifier` accepts validation P gold plans: view 0 {N(gold.View0)}, view 1 {N(gold.View1)}, view 2 {N(gold.View2)}, each of {N(gold.Plans)}.");
        int reReads1 = 0, reReads2 = 0, twice = 0, twiceOk = 0;
        foreach (var e in p)
        {
            var decls = SMatrixPlanVerifier.Declare(View2Extractor.Of(e.Request));
            if (SMatrixPlanVerifier.Verify(data.InView(e, 1).Output, SMatrixPlanVerifier.Declare(RequestView.Of(e.Request, 1)), ActionRegistry.Default()).ReReads > 0) reReads1++;
            if (SMatrixPlanVerifier.Verify(View2Data.GoldOf(data, e), decls, ActionRegistry.Default()).ReReads > 0) reReads2++;
            if (Violations.ReRead(View2Data.GoldOf(data, e)) is not { } repeated) continue;
            twice++;
            if (SMatrixPlanVerifier.Verify(repeated, decls, ActionRegistry.Default()) is { Ok: true, ReReads: > 0 }) twiceOk++;
        }
        sb.AppendLine($"- gold plans that read a register more than once: view 1 {N(reReads1)}, view 2 {N(reReads2)}, each of {N(p.Count)}. With");
        sb.AppendLine($"  their first register-reading step repeated (a valid re-read): {N(twiceOk)} of {N(twice)} accepted.");
        var synthetic = Violations.Refusals(data, p);
        sb.AppendLine($"- synthetic violations, one rule planted in each: {N(synthetic.Sum(s => s.Planted))} planted; refused for the planted rule:");
        foreach (var s in synthetic) sb.AppendLine($"  {s.Rule} {N(s.Refused)} of {N(s.Planted)};");
        sb.AppendLine().AppendLine("## The anti-vacuity floor on validation").AppendLine();
        var (one, two) = View2Lookup.Floor(data, data.Train, data.Validation, e => View2Data.GoldOf(data, e));
        sb.AppendLine("W0_Seam's cue table built from the training split, keyed in view 1 (as W0_Seam pinned it) and in view 2 (the view-2");
        sb.AppendLine("register kinds where they stand), each answering in its own view. \"Right\" is the gold output exactly.").AppendLine();
        sb.AppendLine("| category | requests | view 1: sure | view 1: right | view 2: sure | view 2: right |");
        sb.AppendLine("|---|---:|---:|---:|---:|---:|");
        foreach (var (a, b) in one.Zip(two))
            sb.AppendLine($"| {a.Category} | {N(a.Requests)} | {N(a.Sure)} | {N(a.Right)} | {N(b.Sure)} | {N(b.Right)} |");
        return sb.ToString();
    }

    /// <summary>results/split_audit_run1.md.</summary>
    public static string SplitAudit(PhData data)
    {
        var registry = ActionRegistry.Default();
        var replies = ReplyInventory.Of(data.Sources);
        var sb = new StringBuilder();
        sb.AppendLine("# W1E_View2AndEval: Pass 3 split audit, run 1").AppendLine();
        sb.AppendLine($"Dated measurement, {Date}: `PASS3_SPLIT_SPEC.md`'s checks demonstrated on Pass 2's training split (held");
        sb.AppendLine("role: none) against its validation split, read through W0_Seam's `PhData`. Pass 2's held-out split is not read.").AppendLine();
        var o = Pass3SplitAuditor.Overlap(data.Train, data.Validation);
        sb.AppendLine("## 1. Overlap, validation against training").AppendLine();
        sb.AppendLine($"Validation examples (of {N(o.Held)}) sharing with training (of {N(o.Train)}):").AppendLine();
        sb.AppendLine($"- an example id: {N(o.Ids)}");
        sb.AppendLine($"- a prompt (the leakage audit's tokens): {N(o.Prompts)}");
        sb.AppendLine($"- a template (prompt with each annotated value replaced by its slot): {N(o.Templates)}");
        sb.AppendLine($"- a request 4-gram (core `OverlapAudit`, n = {OverlapAudit.RequestN}): {N(o.Grams)}");
        sb.AppendLine($"- an audited value, whole text: {N(o.Values)}").AppendLine();
        var cases = data.Validation.Where(e => e.Category == Category.P).Select(e => (View2Extractor.Of(e.Request), View2Data.GoldOf(data, e))).ToList();
        var reader = CueReader.For(data.Sources);
        var guards = new PlanGuards(data.Sources.Roles, data.Sources.Families, registry);
        var ren = Pass3SplitAuditor.Renaming(cases, v => string.Join(" || ", View2Lookup.Read(reader, guards, v.Request, v).Keys), registry, 20261223, 4);
        var raw = Pass3SplitAuditor.Renaming(cases, v => v.Text, registry, 20261223, 4);
        sb.AppendLine("## 2. Register renaming and declaration order").AppendLine();
        sb.AppendLine($"Validation P, view 2: {N(ren.Cases)} requests with their gold, {N(ren.Renamings)} consistent renamings and {N(ren.Shuffles)}");
        sb.AppendLine($"declaration-order shuffles (SplitMix64, seed 20261223). Verdict changes: {N(ren.VerdictChanges)}. Lookup-key changes (the floor's");
        sb.AppendLine($"three view-2 keys): {N(ren.KeyChanges)}. Renamed views that failed to restore their request: {N(ren.RestoreFailures)}. Control: a key that is the");
        sb.AppendLine($"view's raw text changes under {N(raw.KeyChanges)} of {N(raw.Renamings)} renamings (it must not be used as a lookup key).").AppendLine();
        sb.AppendLine("## 3. Atom and compound divergence").AppendLine();
        sb.AppendLine($"D_A = 1 − C_{F(Pass3SplitAuditor.AtomAlpha)[..3]}, D_C = 1 − C_{F(Pass3SplitAuditor.CompoundAlpha)[..3]} (Keysers et al. 2020), training (P) against validation (Q),");
        sb.AppendLine("over gold outputs; atoms and compounds as `PASS3_SPLIT_SPEC.md` §3 defines them.").AppendLine();
        sb.AppendLine("| outputs | training | validation | atom kinds | compound kinds | D_A | D_C | validation compound kinds unseen | validation examples with one |");
        sb.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var (name, view) in new[] { ("view 1", 1), ("view 2", 2) })
        {
            string Out(Example e) => view == 1 ? data.InView(e, 1).Output : View2Data.GoldOf(data, e);
            foreach (var (cname, filter) in new (string, Func<Example, bool>)[] { ("all", _ => true), ("P", e => e.Category == Category.P) })
            {
                var d = Pass3SplitAuditor.Dbca([.. data.Train.Where(filter).Select(Out)], [.. data.Validation.Where(filter).Select(Out)], replies);
                sb.AppendLine($"| {name}, {cname} | {N(d.Train)} | {N(d.Held)} | {N(d.AtomKinds)} | {N(d.CompoundKinds)} | {F(d.AtomDivergence)} | {F(d.CompoundDivergence)} | {N(d.HeldCompoundKindsUnseen)} | {N(d.HeldExamplesWithUnseenCompound)} |");
            }
        }
        sb.AppendLine().AppendLine("## 4. Cue words").AppendLine();
        var use = Pass3SplitAuditor.CueWordUse(data.Sources, data.Train.Select(e => e.Request));
        var trainFrames = new HashSet<string>(data.Train.SelectMany(Pass3SplitAuditor.FrameTokens), StringComparer.Ordinal);
        var newWords = new SortedSet<string>(data.Validation.SelectMany(Pass3SplitAuditor.FrameTokens).Where(t => !trainFrames.Contains(t)), StringComparer.Ordinal);
        var holding = data.Validation.Where(e => Pass3SplitAuditor.FrameTokens(e).Any(newWords.Contains)).ToList();
        var cue = Pass3SplitAuditor.UnseenCues([.. data.Train.Select(e => e.Request)], [.. holding.Select(e => e.Request)], newWords);
        sb.AppendLine($"- lexicon cue words (words of cues' fixed runs): {N(use.Count)}; held by no training request: {N(use.Count(kv => kv.Value == 0))}.");
        sb.AppendLine($"- words of validation frames (requests with annotated values blanked) that no training frame holds: {N(newWords.Count)};");
        sb.AppendLine($"  validation requests holding one: {N(holding.Count)} of {N(data.Validation.Count)}. Read as an unseen-cue split (those requests");
        sb.AppendLine($"  held, those words held-only), the audit finds {N(cue.TrainWithHeldWord)} of {N(cue.Train)} training requests holding one anywhere,");
        sb.AppendLine($"  values included ({N(cue.LeakedWords.Count)} of the words). Pass 2's validation is not an unseen-cue split;");
        sb.AppendLine("  `PASS3_SPLIT_SPEC.md` §4 says how to build one.").AppendLine();
        sb.AppendLine("## 5. Reply inventory").AppendLine();
        int fixedTrain = 0, fixedVal = 0;
        var filledTrain = new HashSet<string>(StringComparer.Ordinal);
        var filledVal = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (split, fills) in new[] { (data.Train, filledTrain), (data.Validation, filledVal) })
            foreach (var e in split.Where(e => e.Category != Category.P))
            {
                var text = ((System.Text.Json.Nodes.JsonObject)JsonValues.Parse(e.Output)!)["text"]!.GetValue<string>();
                var d = replies.Decompose(text) ?? throw new DataException($"{e.Id}: a reply outside the inventory");
                if (d.Entry.Template) fills.Add(text);
                else if (ReferenceEquals(split, data.Train)) fixedTrain++;
                else fixedVal++;
            }
        sb.AppendLine($"- distinct gold reply texts in the families: {N(replies.Entries.Count)} = {N(replies.Fixed)} fixed + {N(replies.Templates)} templates with two slots.");
        sb.AppendLine($"- filled templates the parts allow: {N(replies.FilledCount)}; distinct ones in training {N(filledTrain.Count)}, in validation {N(filledVal.Count)}.");
        sb.AppendLine($"- every reply of training ({N(data.Train.Count(e => e.Category != Category.P))}) and validation ({N(data.Validation.Count(e => e.Category != Category.P))}) decomposes into an entry (and two fills).");
        sb.AppendLine().AppendLine("## 6. Held frames").AppendLine();
        sb.AppendLine("Distinct templates (`Pass3SplitAuditor.Template`: the request with each annotated value replaced by its slot) per");
        sb.AppendLine("category, and the sampling SD of a score near 0.5 over the category's validation requests, 100·√(0.25/N) points, which");
        sb.AppendLine("more frames alone can't lower (`PASS3_SPLIT_SPEC.md` §4).").AppendLine();
        sb.AppendLine("| category | validation requests | validation templates | training requests | training templates | sampling SD (points) |");
        sb.AppendLine("|---|---:|---:|---:|---:|---:|");
        foreach (var cat in new[] { Category.P, Category.U, Category.O, Category.K })
        {
            var held = data.Validation.Where(e => e.Category == cat).ToList();
            var seen = data.Train.Where(e => e.Category == cat).ToList();
            double sd = 100 * Math.Sqrt(0.25 / held.Count);
            sb.AppendLine($"| {cat} | {N(held.Count)} | {N(held.Select(Pass3SplitAuditor.Template).Distinct(StringComparer.Ordinal).Count())} | {N(seen.Count)} | {N(seen.Select(Pass3SplitAuditor.Template).Distinct(StringComparer.Ordinal).Count())} | {Math.Round(sd, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture)} |");
        }
        return sb.ToString();
    }

    /// <summary>Writes the results files that don't exist yet into <paramref name="directory"/>; never overwrites one.</summary>
    public static IReadOnlyList<string> WriteNew(PhData data, string directory)
    {
        var written = new List<string>();
        foreach (var (name, compose) in new (string, Func<PhData, string>)[] { (View2File, View2Run), (SplitAuditFile, SplitAudit) })
        {
            string path = Path.Combine(directory, name);
            if (File.Exists(path)) continue;
            AtomicFile.WriteText(path, compose(data));
            written.Add(path);
        }
        return written;
    }
}
