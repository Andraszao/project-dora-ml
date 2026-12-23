# W1D_LossMask: PR notes

EXPERIMENTAL (`ph/README.md`): outside `PATHWAY.md`, not pre-registered, trains nothing, decodes no model, supports
no accuracy claim. Written 2026-12-23 on branch `ph-w1d`, cut from `c0476d2`.

The brick builds and checks a "selective" loss mask (the owner's roadmap; HyFunc, arXiv 2602.13665): a gold output's
bytes that the decoder's schema mask writes without reading the model leave the loss, and every other position
`TrainingSequence.Build` scores stays scored. It changes no engine file. The trainer's side is a request below.

## Public API (namespace `Doryn.PostHorizon.W1D_LossMask`)

| Member | What it does |
|---|---|
| `SchemaForcedMaskBuilder.ForcedBytes(output, view, budget = 512, schema = null)` | Per output byte (UTF-8): forced when the decoder's grammar allows only that byte, with the budget less the bytes before it left. Refuses (`InvalidDataException`) an output the grammar doesn't accept whole within the budget |
| `SchemaForcedMaskBuilder.Scored(built, forced, on = true)` | `built.Scored` less each position whose target is a forced output byte; `on: false` returns a copy of `built.Scored` |
| `SchemaForcedMaskBuilder.Apply(built, forced, output, view, budget, schema)` | `Scored`, refused unless `LossMaskIntegrity` accepts it: use it for forced flags from anywhere else |
| `SchemaForcedMaskBuilder.For(PhData, generated, view, arm = A0, stage = 0, on = true, budget)` | One generated (view-0) example as an arm trains on it in a view: `MaskedSequence(Example, View, Built, Forced, Masked)`, checked |
| `SchemaForcedMaskBuilder.Grammar(view)`, `.Schema`, `.DecoderBudget` (512), `.FirstOutputPrediction(built, n)` | The decoder's grammar for a view (`PlanSchema.AdHoc` of the default registry; view 1's registers, none in view 0), its budget, and where output byte 0 is predicted (`built.Length − 2 − n`, the `<\|plan\|>` position) |
| `DecoderReplay.Forced(output, view, budget, schema)` | `Generator`'s schema-mask loop replayed on a gold output with the sampler replaced by the gold byte (`ForcedRun` in runs of `Generator.PrefillRows`, `FillMask` otherwise); no model |
| `LossMaskIntegrity.Problems(...)` / `.Check(...)` | The safety invariant against the replay: the mask scores nothing Build doesn't, and every dropped position predicts an output byte, found after the sequence's own `<\|plan\|>`, that the decoder writes as forced |
| `LossMaskMeasurement.Of(PhData, views)`, `.One(...)`, `.ToMarkdown(date)`, `.Write(path, text)`; `MaskCounts` | The measurement in `results/` |

## What is forced, and the end of the sequence

A byte is forced exactly when `Generator` under `GenerationRequest.Schema` (`eval --mask schema`, the pilot's and Pass
2's exam reading) would write it from `PlanGrammar.ForcedRun` without calling the sampler, at the evaluation budget
(`PlanEvaluation.MaxJsonTokens`, 512). So these stay scored: the kind's first byte (reply, actions or workflow); each
byte of an action name up to the one that makes it unique (`t`, then `u` in `text.upper@1`); every byte of a literal
value and its closing quote; a register's digit when two or more registers fit; `]` or `,` (another step or not); every
byte of a reply's text, K templates' fixed words and both filled slots included. Forced and dropped: `{"kind":"`, the
rest of a kind, keys, step ids, the rest of an action name, `"params":{`, a string value's opening quote, braces, and
in view 1 `inputs.argN }}"` when only one register fits.

**The end of the sequence stays scored (decided).** `PlanGrammar` is an automaton over bytes 0–255; `<|eos|>` is none
of them, and no `Only` call names it. Under the schema and JSON masks the decode stops when the plan is complete and
never reads that prediction, so dropping it would be safe there; but the unmasked readout (`eval --decode both`) ends
its JSON at `<|eos|>`. Keeping one position a sequence costs nothing and keeps the invariant purely about bytes.

The trace (A1, A2's stages) and the `<|plan|>` that ends it are not under the plan grammar, so they stay scored.

## Checks (tests in `tests/LossMaskTests.cs`, 31; planted bugs in `mutations.txt`, 14, all caught)

- **Integrity.** `LossMaskIntegrity` refuses masks that drop the reply-or-actions byte (P, U, K; both views), a
  literal value's first byte, a register digit with two registers, the first byte of K's first slot and the last byte
  of its second (all three K templates), the `<|eos|>` prediction, trace bytes and the `<|plan|>` prediction (A1), a
  position Build leaves out, and a mask of another length or for another output; `Apply` refuses the same drops given
  as forced flags.
- **Flag off.** With `on: false`, every validation sequence's mask equals Build's `Scored` (both views), and an
  all-false forced array reproduces it too. `ModelGradient.Run` on Build's sequence and on the flag-off sequence gives
  the same loss and gradient bit for bit, on `ModelConfig.Tiny` in F32 with `TrainableModel.Synthetic(…, 2026)` (gate
  6's gradient tests' model), for the shortest view-1 sequence of each category, as A0, A1 and A2 at stage 1.
- **Smoke.** With the mask on, the same sequences give a finite loss and finite, non-zero gradients, the same bits on
  two runs, fewer scored tokens than Build and a different loss; through the trainer's `GradientBatch`, one thread and
  two give the same bits.
- **Agreement.** On Pass 2's validation split (2,200, through `PhData`), in views 1 and 0, the builder's forced bytes
  equal the decoder replay's on every byte of every output, and no mask is refused. These two bars (100% agreement,
  zero refusals) are committed with the tests, before the committed measurement (see the disclosure at the end).
- **Alignment.** For A0, A1, A2 at stages 1 and 3, the mask is Build's less exactly the positions `plan + j` whose
  next token is a forced output byte j; tokens, thought position and steps are untouched; `<|eos|>`'s prediction and
  everything before `<|plan|>` keep Build's values.

## Request: the trainer's hook (for a later engine brick, between waves)

`doryn train` has no loss-mask option (REPO_MAP §4). Nothing under `src/`, `tools/` or `tests/` may reference `ph/`
(`CLAUDE.md`), so the hook can't call this brick: the builder's core moves into the engine as a new file, and the
trainer gets an opt-in flag, default off. Moving it is a brick of its own under the engine's rules (gate 6 tests,
planted bugs in `MUTATIONS`, gate 0's checks, the docs); this brick's tests and planted bugs are its starting material.

The seam adds 26 lines and removes 7 in five engine files, and changes 2 in one test: more than the card's 10–15, for
two reasons. A view-1 example (`DataGenerator.InView`) doesn't carry its request's registers, which the decoder's
grammar needs, so the example keeps them (`Example.Registers`, never serialized). And a run resumes from its
checkpoint, which must record the flag, so a masked run writes checkpoint version 4 (version 3 is the horizon
schedule's; a run without the flag writes the version it writes today, byte for byte). `TrainingRun`'s validation loss keeps Build's mask, so its curve
reads like the pilot's. Exports name the flag in their provenance (` sfl`), and `summary.json` gets `"loss_mask"`.

**Default off stays bit for bit.** With the flag false, `NextBatch` returns the sequences it returns today, the
checkpoint version, provenance and summary don't change, and nothing else reads `Example.Registers`. Checked on
2026-12-23 in a scratch copy of `c0476d2` (outside the repository) with both diffs applied: `dotnet build Doryn.sln`
passes with warnings as errors, and 24 engine tests pass: `ATinySeededRunOfEachArmKeepsItsPinnedBits` (five pinned
steps of each arm), `TwoHundredStepsGiveThePinnedBits`, every `TrainerTests` and `HorizonTests` test (with the edit
to `TrainerTests` below) and `RegisterFormTests.TrainTakesTheViewFromTheCommandLineAndResumesOnlyUnderIt`. A
throwaway test (not proposed) passed too: with the flag on, A0 in view 1 on `Tiny` draws the same batch, drops only
scored positions, keeps `<|eos|>`, takes a finite step, writes checkpoint version 4 that reads back to the same
options and bytes (under the horizon schedule too), and puts ` sfl` in the provenance; with it off, version 2 and no
` sfl`. Gates 0–6 in full were not run: the engine brick that applies this runs them.

Also needed in that brick (text, not in the diff): `[--loss-mask full|schema-forced]` in `Cli.cs`'s usage, version 4
in `TrainingCheckpoint`'s layout comment, the option in `SPEC.md`, and a test that pins one seeded masked step.

### The new engine file

```diff
--- /dev/null
+++ b/src/Doryn.Core/Training/SchemaForcedMask.cs
@@ -0,0 +1,48 @@
+using System.Text;
+using Doryn.Automation.Actions;
+using Doryn.Automation.Planning;
+using Doryn.Model;
+
+namespace Doryn.Training;
+
+/// <summary>
+/// Opt-in (<c>doryn train --loss-mask schema-forced</c>; ph/W1D_LossMask): an output byte that the decoder's schema
+/// mask (B-16, <c>eval --mask schema</c>) allows alone, with <see cref="PlanEvaluation.MaxJsonTokens"/> less the bytes
+/// before it left, leaves the loss. Every other position <see cref="TrainingSequence.Build"/> scores stays scored:
+/// the kind's first byte, each choice inside an action name, each value, a register choice among two or more, whether
+/// another step follows, a reply's whole text, the trace, and &lt;|eos|&gt;, which is not a byte the grammar decides.
+/// </summary>
+public static class SchemaForcedMask
+{
+    /// <summary>The decoder's schema: the default registry's scope-free actions.</summary>
+    public static PlanSchema Schema { get; } = PlanSchema.AdHoc(ActionRegistry.Default());
+
+    /// <summary>Per output byte: whether the decoder's grammar allows only it. Refuses an output the grammar can't write.</summary>
+    public static bool[] Forced(string output, IReadOnlyList<Register>? registers, int budget = PlanEvaluation.MaxJsonTokens)
+    {
+        var bytes = Encoding.UTF8.GetBytes(output);
+        var grammar = new PlanGrammar(Schema, registers);
+        var forced = new bool[bytes.Length];
+        for (int i = 0; i < bytes.Length; i++)
+        {
+            int after = grammar.MinBytesToCompleteAfter(bytes[i]);
+            if (after < 0 || after > budget - i - 1) throw new DataException($"output byte {i} doesn't fit the plan schema");
+            forced[i] = grammar.Only(budget - i) == bytes[i];
+            grammar.Accept(bytes[i]);
+        }
+        if (!grammar.IsComplete) throw new DataException("the output ends before its plan does");
+        return forced;
+    }
+
+    /// <summary><paramref name="s"/>, the sequence of <paramref name="e"/> in its model's view, with each forced output byte's prediction out of the loss.</summary>
+    public static TrainingSequence Apply(TrainingSequence s, Example e)
+    {
+        var forced = Forced(e.Output, e.View == RequestView.Raw ? null : e.Registers);
+        int first = s.Length - 2 - forced.Length;                       // <|plan|>: its position predicts output byte 0
+        if (first < 0 || s.Tokens[first] != SpecialTokens.Plan) throw new ArgumentException($"{e.Id}: the sequence doesn't end with its output");
+        var scored = (bool[])s.Scored.Clone();
+        for (int j = 0; j < forced.Length; j++)
+            if (forced[j]) scored[first + j] = false;
+        return s with { Scored = scored };
+    }
+}
```

### The seam

```diff
--- a/src/Doryn.Core/Training/DataGenerator.cs
+++ b/src/Doryn.Core/Training/DataGenerator.cs
@@ -51,6 +51,9 @@
     /// </summary>
     public int View { get; init; }
 
+    /// <summary>The registers of the view the example is in (<see cref="DataGenerator.InView"/>); none in view 0. Never serialized.</summary>
+    public IReadOnlyList<Register> Registers { get; init; } = [];
+
     /// <summary>Slots named in the closed lexicon (separators): spelled in words, not values (PATHWAY §12).</summary>
     public static bool IsClosed(string slot) => slot is "sep" or "sep2";
 
@@ -525,7 +528,7 @@
         string output = e.Output;
         if (e.Category == Category.P) output = RegisterForm(e, v);
         else Templates(e, v);                                           // checks the spans; a reply reads no register
-        return e with { Request = v.Text, Output = output, View = view };
+        return e with { Request = v.Text, Output = output, View = view, Registers = v.Registers };
     }
 
     /// <summary>
--- a/src/Doryn.Core/Training/Trainer.cs
+++ b/src/Doryn.Core/Training/Trainer.cs
@@ -46,6 +46,9 @@
 
     /// <summary>The first 16 hex digits of the data manifest's SHA-256, carried into checkpoints and provenance.</summary>
     public string Manifest { get; init; } = "";
+
+    /// <summary>Opt-in (<see cref="SchemaForcedMask"/>): output bytes the decoder's schema mask forces leave the loss. False keeps every bit.</summary>
+    public bool SchemaForcedLoss { get; init; }
 }
 
 /// <summary>
@@ -112,9 +115,11 @@
     {
         int stage = TrainingPlan.Stage(Options.Schedule, Options.Arm, Step, Options.Steps);
         var examples = _sampler.Batch(Step, Options.BatchSize);
-        return (examples, [.. examples.Select(e => TrainingPlan.Sequence(Options.Arm, stage, e))], stage);
+        return (examples, [.. examples.Select(e => Masked(TrainingPlan.Sequence(Options.Arm, stage, e), e))], stage);
     }
 
+    private TrainingSequence Masked(TrainingSequence s, Example e) => Options.SchemaForcedLoss ? SchemaForcedMask.Apply(s, e) : s;
+
     /// <summary>Takes step <see cref="Step"/>.</summary>
     /// <exception cref="InvalidOperationException">The run is finished.</exception>
     public StepReport TrainStep()
@@ -150,7 +155,7 @@
     /// </summary>
     public static string ProvenanceOf(TrainerOptions o, long step, bool averaged) =>
         $"{TrainingPlan.Name(o.Arm)} s{o.Seed} t{step}/{o.Steps}"
-        + (o.Schedule == TrainingSchedule.Fractional ? "" : " " + TrainingPlan.Name(o.Schedule))
+        + (o.Schedule == TrainingSchedule.Fractional ? "" : " " + TrainingPlan.Name(o.Schedule)) + (o.SchemaForcedLoss ? " sfl" : "")
         + $" m{o.Manifest} {(averaged ? "avg" : "raw")}";
 
     /// <summary>SHA-256 of the raw parameter bits (little-endian floats), the run's fingerprint.</summary>
--- a/src/Doryn.Core/Training/TrainingCheckpoint.cs
+++ b/src/Doryn.Core/Training/TrainingCheckpoint.cs
@@ -28,13 +28,14 @@
 public static class TrainingCheckpoint
 {
     private static readonly byte[] Magic = "DORYNCKP"u8.ToArray();
-    private const uint Version = 3;   // the highest version this build reads
+    private const uint Version = 4;   // the highest version this build reads
 
     /// <summary>The lowest version that holds <paramref name="c"/>: 2 when it uses a field of weight format 1.1, else 1.</summary>
     public static uint VersionFor(ModelConfig c) => WeightFileFormat.MinorFor(c) == 0 ? 1u : 2u;
 
     /// <summary>A trainer's version: 3 for a schedule other than the fractional one, else <see cref="VersionFor(ModelConfig)"/>.</summary>
-    public static uint VersionFor(TrainerOptions o, ModelConfig c) => o.Schedule == TrainingSchedule.Fractional ? VersionFor(c) : 3u;
+    public static uint VersionFor(TrainerOptions o, ModelConfig c) =>
+        o.SchemaForcedLoss ? 4u : o.Schedule == TrainingSchedule.Fractional ? VersionFor(c) : 3u;
 
     /// <summary>Writes the trainer's state to <paramref name="path"/> (atomically).</summary>
     public static void Write(Trainer trainer, string path) => IO.AtomicFile.Write(path, Serialize(trainer));
@@ -60,6 +61,7 @@
             w.Write(o.AverageDecay);
             w.Write(o.Manifest);
             if (version >= 3) w.Write((byte)o.Schedule);
+            if (version >= 4) w.Write(o.SchemaForcedLoss);
             WriteConfig(w, trainer.Model.Config, version);
             w.Write(p);
             w.Write(trainer.Step);
@@ -102,8 +104,10 @@
         if (version >= 3)
         {
             options = options with { Schedule = (TrainingSchedule)r.ReadByte() };
-            if (!Enum.IsDefined(options.Schedule) || options.Schedule == TrainingSchedule.Fractional)
+            if (!Enum.IsDefined(options.Schedule) || (version == 3 && options.Schedule == TrainingSchedule.Fractional))
                 throw new InvalidDataException($"a version 3 checkpoint of schedule {(int)options.Schedule}; version 3 holds the horizon schedule");
+            if (version >= 4 && !(options = options with { SchemaForcedLoss = r.ReadBoolean() }).SchemaForcedLoss)
+                throw new InvalidDataException("a version 4 checkpoint holds a run with the schema-forced loss mask");
         }
         var config = ReadConfig(r, version);
         if (version < 3)
--- a/src/Doryn.Core/Training/TrainingRun.cs
+++ b/src/Doryn.Core/Training/TrainingRun.cs
@@ -236,6 +236,7 @@
             summary["schedule"] = TrainingPlan.Name(o.Schedule);
             summary["kept_steps"] = new JsonArray([.. TrainingPlan.KeptSteps(o.Schedule).Select(s => (JsonNode)s)]);
         }
+        if (o.SchemaForcedLoss) summary["loss_mask"] = "schema-forced";
         return summary;
     }
 
--- a/tools/Doryn.Cli/RunCommands.cs
+++ b/tools/Doryn.Cli/RunCommands.cs
@@ -31,7 +31,7 @@
     public static int Train(Args args, TextWriter o)
     {
         args.Expect(0, 0, "dir", "arm", "seed", "steps", "out", "config", "threads", "minutes", "eval-every", "eval-sample", "exports",
-                    "save-every", "for", "relative-convergence", "request-view", "pass", "schedule");
+                    "save-every", "for", "relative-convergence", "request-view", "pass", "schedule", "loss-mask");
         string dir = args.Option("dir", "data");
         string outDir = args.Option("out") ?? throw new UsageException("train needs --out DIR");
         var arm = ParseArm(args.Option("arm") ?? throw new UsageException("train needs --arm A0|A1|A2|A2-O|A2-1"));
@@ -61,6 +61,12 @@
             Schedule = schedule,
             Threads = threads,
             Manifest = DataManifest.ShortHash(manifest),
+            SchemaForcedLoss = args.Option("loss-mask", "full") switch
+            {
+                "full" => false,
+                "schema-forced" => true,
+                var m => throw new UsageException($"--loss-mask takes full or schema-forced, not '{m}'"),
+            },
         };
         var config = ModelConfig.Preset(args.Option("config", "small"));
         if (tau is { } r) config = config with { ConvergenceEpsilon = 0f, RelativeConvergence = r };
--- a/tests/Doryn.Core.Tests/TrainerTests.cs
+++ b/tests/Doryn.Core.Tests/TrainerTests.cs
@@ -221,8 +221,8 @@
             return b;
         }
         string Refused(byte[] b) => Assert.Throws<InvalidDataException>(() => TrainingCheckpoint.Deserialize(b, train, 1)).Message;
-        Assert.Equal("checkpoint version 4; this build reads 1 to 3", Refused(Patched(8, BitConverter.GetBytes(4u))));
-        Assert.Equal("checkpoint version 0; this build reads 1 to 3", Refused(Patched(8, BitConverter.GetBytes(0u))));
+        Assert.Equal("checkpoint version 5; this build reads 1 to 4", Refused(Patched(8, BitConverter.GetBytes(5u))));
+        Assert.Equal("checkpoint version 0; this build reads 1 to 4", Refused(Patched(8, BitConverter.GetBytes(0u))));
         // Version 3 is Tier 4's horizon schedule (HorizonTests): a fractional run's file relabelled 3 is refused.
         Assert.Contains("version 3 holds the horizon schedule", Refused(Patched(8, BitConverter.GetBytes(3u))));
         Assert.Contains("version 1 holds", Refused(Patched(At, BitConverter.GetBytes(0f))));
```

## Draft protocol for a later dated PATHWAY §12 entry (a proposal for the owner, not a decision)

> **YYYY-MM-DD, a side probe: A0 with the schema-forced loss mask (validation only).** Entered before the run.
> - **Question.** Does dropping the bytes the schema mask forces from A0's loss (`ph/W1D_LossMask`; their share of
>   Pass 2's validation gold, by category and view, is in its `results/lossmask_run1.md`) change what A0 learns at
>   the pilot's budget? Per sequence the loss is the mean over its scored positions, so each remaining decision byte
>   weighs more, by the ratio of Build's scored positions to the mask's.
> - **Run.** One run: `doryn train --arm A0 --seed 2026 --schedule horizon --pass 2 --request-view 1
>   --relative-convergence 0.02 --loss-mask schema-forced`, everything else as the pilot's A0 (3,900 steps, batch
>   32). About 11 hours at the pilot's pace (its A0 took 39,496 s, median step 10.3 s, 4 threads); the mask adds a
>   few milliseconds a step. Only after the engine brick with the hook is merged with gates 0–6 green.
> - **Comparator.** The pilot's A0 (seed 2026, raw export at step 3,900, SHA-256 `40b12a2f…cab87`): on validation
>   under the schema mask and the exact reply rule (Tier 1), 1,642 of 2,200 (0.746, interval 0.729–0.764), unsafe
>   acts 34 of 900, P answered by a reply 84 of 1,300, step F1 0.832 (its reading of 2026-12-22).
> - **Reading.** The masked run's raw export at step 3,900, decoded on validation (2,200) exactly as the comparator
>   (`eval --mask schema --reply-rule exact`, one thread or more: the decode is greedy), and scored by Tier 1's rule.
>   Reported: correct of 2,200 and the paired difference with the comparator (both directions counted, with an exact
>   sign test on the discordant pairs), unsafe acts of 900, `reply_rate_p`, step F1, by category and form. Reported
>   only: the JSON-mask and unmasked readings, which are expected to fall, because the masked model is never trained
>   to spell what the schema mask writes for it (keys, ids, the rest of action names): that decode is the only one
>   this arm is fit for. Also the validation-loss curve, measured with Build's mask as in the pilot.
> - **Reading rule.** "Worth an arm in Pass 3" if the masked run reads at least 0.02 above the comparator (44 of
>   2,200, the pilot rule's margin) and has no more unsafe acts (≤ 34 of 900). Otherwise the mask is not carried into
>   Pass 3, and the reading is reported as it is. Either way one seed decides nothing on its own: an arm in Pass 3
>   comes with its own pre-registration and three seeds.
> - **Never.** Pass 2's held-out split is spent and is not read; nothing is selected, examined, exported or shipped;
>   the hold on seeds 2027 and 2028 is neither lifted nor used. This entry doesn't change Pass 3's matrix.

## Where this brick departs from its card, and why

1. **Action-name bytes.** The card lists "every action name … byte" among what stays scored, and also says a forced
   byte is dropped. They conflict: the grammar forces the rest of a name once a prefix makes it unique (`ext.` after
   `t`, `pper@1"` after `u`), and the decoder writes those bytes without reading the model. The card's definition and
   invariant win: the choosing bytes stay scored, the forced rest is dropped. The same holds for `inputs.argN }}"`
   when only one register fits a parameter: forced, so dropped; with two or more the digit stays scored.
2. **The end of the sequence** stays scored; the card asked for the decision (above).
3. **The budget.** "Forced" is the decoder's: `Only` with 512 less the bytes written, as `ForcedRun` steps it. A
   tight budget can force more (a test shows it); `results/lossmask_run1.md` reports, beside the mask, the bytes the
   schema forces with no budget at all, so any byte forced only by the budget shows.
4. **Agreement with the decoder** is checked against a replay of `Generator`'s loop with the gold bytes, not by
   running `Generator`, since the brick decodes no model; the replay calls `ForcedRun` and `FillMask`, the builder
   calls `Only`, so the two share no stepping code.
5. **The hook** is 26 + 2 lines plus a new engine file, not 10–15 (reasons above), and it can't call this brick.
6. **The measurement** is written by a test when `W1D_LOSSMASK_RESULTS` names a file (outside the repository); a
   brick has no CLI and may not start a process. The committed results file holds those tables with the context.
7. **The smoke check** also runs the trainer's `GradientBatch` on one thread and on two (more than the card asked).

## Disclosure: an exploratory run before commit 1

While building, the measurement code printed its tables once (2026-12-23), before the tests and this file were
committed. The bars committed with the tests are the card's invariants (every byte agrees with the decoder, no mask
refused, the flag off is Build's bit for bit), not thresholds tuned to that run. The committed `results/lossmask_run1.md`
is a fresh run of the code in commit 1.
