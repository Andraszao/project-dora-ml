# Pass 3's held splits: a draft specification

**Status: a draft for the owner, not a decision.** It is EXPERIMENTAL (`ph/README.md`): outside PATHWAY.md's
matrix, never examined or shipped. PATHWAY changes only through a dated §12 entry that the owner signs. Every number
here is a dated measurement (2026-12-23) on Pass 2's training or validation split, read through W0_Seam's `PhData`,
and its figures are in `results/split_audit_run1.md` and `results/view2_run1.md`. None of them is an accuracy of a
model, and Pass 2's held-out split was not read.

The checks below are built in `src/Pass3SplitAuditor.cs`, `src/SMatrixPlanVerifier.cs`, `src/View2Lookup.cs` and
`src/ReplyInventory.cs`, and each one is tested against a planted leak (`tests/AuditTests.cs`, `mutations.txt`).

## 1. Overlap: every held split against training

For each held split, against the training split (and, as in Pass 2, against every earlier split):

| check | what is compared | built from | bar proposed |
|---|---|---|---|
| example id | `Example.Id` | ordinal equality | 0 |
| prompt | the request's tokens (core `OverlapAudit.Tokens`, which lower-cases and normalises spacing) | `Pass3SplitAuditor.Prompt` | 0 |
| template | the request with each annotated value replaced by its slot's name, lower case, spacing normalised | `Pass3SplitAuditor.Template` | reported; 0 for a split that claims unseen frames |
| request 4-grams | core `OverlapAudit.Compare` at `OverlapAudit.RequestN` = 4 | reused as is | 0 |
| values | audited values (`Example.AuditedValues`), whole normalised text, `OverlapAudit.WholeText` | reused as is | 0 |

The template check is the one the generator's own audit lacks: two requests that differ only in their values share
a template, so a held split can share every frame with training while its 4-gram and value audits read zero. On
Pass 2's validation against training all five read 0 of 2,200 (`results/split_audit_run1.md` §1). Each count is the
number of held examples with at least one hit.

## 2. Register renaming and declaration order

A held request read through view 2 names its registers `$0, $1, …` by position. Renaming them consistently, in the
request's text and in the gold plan's reads, must change neither the verifier's verdict (accepted or not, and which
rules refuse) nor any lookup key; shuffling the order the registers are declared in must not change the verdict.
`Pass3SplitAuditor.Renaming` draws random permutations from `SplitMix64` with a fixed seed, renames, restores the
request byte for byte from the renamed view, and counts verdict and key changes. On Pass 2's validation P (1,300
requests, 4 renamings and 4 shuffles each) it reads 0 verdict changes and 0 changes of the floor's three view-2 keys;
a key made of the view's raw text changes under 2,290 of the 5,200 renamings, which is why the floor's keys name a
register by its kind and position, never by its number. Proposed: run it on every Pass 3 held split, bar 0.

## 3. Atom and compound divergence (DBCA)

Keysers et al. (2020) measure how far a held split's distribution of atoms and of compounds is from training's, with
the Chernoff coefficient C_α(P‖Q) = Σ_k p_k^α q_k^(1−α), P training and Q held, and divergences D_A = 1 − C_0.5(atoms)
and D_C = 1 − C_0.1(compounds). The small α for compounds makes D_C read how much of the held compound mass training
never shows, and barely how often training shows the rest.

DORYN's gold outputs are ActionPlans and replies, so its atoms and compounds are defined on them
(`Pass3SplitAuditor.Structure`):

- **Atoms.** Each step's action (`act:text.split@1`); each parameter's source by action (`param:text.split@1.separator=register`),
  where a source is `register`, `register_text`, `step`, `literal`, or an array or object of those (values never
  count); a reply's inventory entry (`reply:7`); a template's two fills (`fill:the length`).
- **Compounds.** Each step whole, its action with every parameter's source (`step:…`); each pair of consecutive
  actions (`pair:math.sum@1>math.eval@1`); the whole chain of a plan of two or more steps (`chain:…`); a filled
  template (`reply:23(the length,lower case)`).
- Each is counted once per example. Keysers et al. also weight a compound down where it occurs mostly inside one
  larger compound; that weighting is left out here (a simplification, stated so).

Measured on Pass 2 (training 24,640 against validation 2,200, `results/split_audit_run1.md` §3): D_A = 0.0164 and
D_C = 0.0010 over all outputs in view 1 (0.0164 and 0.0009 in view 2), with no validation compound that training
lacks. Pass 2's validation is a fresh-surface, same-structure split: it tests new words and frames, never a new
combination. A control in the tests holds every sum family out of a training set and reads every held example with
an unseen compound.

**Proposed for Pass 3** (the owner's choice, not a measurement): one compositional held split, built by holding out a
chosen set of compounds (for example two consecutive-action pairs and the chains that contain them) while every atom
stays in training. Report D_A and D_C for every held split; a compositional split's D_A should stay near Pass 2's
(≤ 0.02) and its D_C should be well above it, with the number of held examples carrying an unseen compound. No bar is
proposed on D_C itself; Keysers et al. sweep it.

## 4. An unseen-cue held split

A held split whose cue words training never shows: a model can't pass it by memorising the shared lexicon.

**Building it from the generator.** The lexicon's roles each list cues (fixed runs of words around slots); Pass 2
already draws fresh `p2.` pools for frames and values. For Pass 3, each role used in the split gets a second cue
list, drawn only into the held split, whose fixed-run words are held-only. The generator writes it like any held
pool, then `Pass3SplitAuditor.UnseenCues` checks, by the audit's tokens: no training request holds a held-only word
anywhere (frames, objects, fillers and values included), and every held request holds one. The generator's existing
refusals still apply (no separator name after "on", "at", "with" or "using" outside its slot, and no arithmetic run, in
any generated prose). Gold is still annotated by the generator, so view 2's agreement check (`View2Data.Disagreement`,
24,640 of 24,640 and 2,200 of 2,200 on Pass 2) runs on it unchanged.

Measured on Pass 2: all 131 lexicon cue words occur in training; every validation request holds a frame word that no
training frame holds (54 such words, 2,200 of 2,200 requests), and 742 of 24,640 training requests hold one of those
words somewhere, inside values (8 of the 54 words). So Pass 2's validation is not an unseen-cue split, and a
held-only word list must be checked against whole training requests, not only frames.

**How many held frames.** The roadmap says held splits need at least 14 times the current held frames to bring the
spread between redraws from 5.7–9.3 points to 2 points or less. Neither the 5.7–9.3 figures nor how they were
measured is in this repository, so this draft can't confirm them. The reasoning, checked:

- If the redraw spread is all between-frame variance and frames are independent, it scales as 1/√F. Going from s₀ to
  2 points needs F/F₀ = (s₀/2)²: 8.1× for s₀ = 5.7, 21.6× for s₀ = 9.3. At 14× the spread is 1.52 to 2.49 points, so
  14× is enough only for the lower end (it is exactly enough for s₀ = 7.48).
- The spread also has a sampling term that more frames don't remove: with N held examples and a score near p, its SD
  is 100·√(p(1−p)/N) points, 1.39 points (variance 1.92) for N = 1,300 at p = 0.5. Write s₀² = v_f + 100²·p(1−p)/N₀,
  where v_f is the frame term at F₀ frames and falls as F₀/F. Reaching 2 points with N held examples needs
  v_f·F₀/F ≤ 4 − 100²·p(1−p)/N. Assuming the roadmap's spreads were read at N₀ = 1,300 (not stated where they come
  from): with N = 1,300, F/F₀ = (s₀² − 1.92)/2.08, which is 14.7× for s₀ = 5.7 and 40.7× for s₀ = 9.3; with N = 2,600,
  F/F₀ = (s₀² − 1.92)/3.04, which is 10.1× and 27.8×.
- **This draft's statement:** fix N per category and the number of held frames together. Measure s₀ on the real Pass 3
  arms by redrawing held frames, split it into its frame and sampling terms as above, then take
  F = F₀ · v_f / (4 − 100²·p(1−p)/N). With the roadmap's own range, 14× is right only at its low end: plan for about
  15× at N = 1,300 if s₀ is near 5.7, and for about 28× with N doubled, or about 41× without, if it is near 9.3.
- **Counting frames needs the generator's help.** An example doesn't record which layout (the generator's frame) it
  was written from. Its template (§1) also varies with objects, fillers and closers, so on Pass 2's validation nearly
  every request is its own template (P 1,283 of 1,300); the per-category counts and sampling floors are in
  `results/split_audit_run1.md` §6. Pass 3's generator should record each example's layout id, so held frames can be
  counted, redrawn and audited (no held layout in training) directly.

## 5. The anti-vacuity floor

Before any arm is read on a new split, two lookups that learn nothing are scored on it first, and an arm is read
only against them:

1. W0_Seam's `CueTable`, as built (view 1 keys, answers in view 1).
2. The same table keyed by view 2 (`View2Lookup`): the cue reader's roles where they stand and view 2's register kinds
   (`$Separator`, `$Run`, `$List`, …) where they stand, answering the view-2 gold. Like W0_Seam's, it answers only a
   key with exactly one training output.

On Pass 2's validation (`results/view2_run1.md`): the view-1 table is sure of 1,506 and right on 1,505 of 2,200 (W0's
pinned reading); the view-2 table is sure of 1,802 and right on 1,801 of 2,200 (P 902 of 1,300, U 600 of 600, O 240
of 240, K 59 of 60). A lookup table, not a model; but it shows that on a same-structure split a register view alone
puts exact-match scores above PATHWAY §9's 0.80 bar. A Pass 3 bar on such a split must be read against this floor, or
it measures the lexicon, not the model.

## 6. The reply head

The gold reply texts of Pass 2's families (`data/families.json`, 61 families, and `data/pass2/families.json`, 29) are
25 distinct texts: 22 fixed (U's questions and conflict reply, O's refusals) and 3 K templates with two slots, `{1}`
and `{2}`, filled by `DataSources.FillReply` with the parts' names (`ReplyInventory`). The six part names are "upper
case", "lower case", "the length", "the word count", "evaluating the expression" and "parsing the JSON". The
templates' parts allow 20 filled texts; training holds all 20, validation 18.

**Proposed head:** not one flat softmax over 26 classes (25 texts and "plan"), which has no class for a filled
template. Instead:

1. an act: plan or reply;
2. for a reply, a reply id over the 25 entries (22 fixed, 3 templates);
3. for a template id, two slot fills, each over the part names, masked to the pairs that template's parts allow
   (first and second differ; `ReplyEntry.Pairs`).

`ReplyInventory.Write(id, first, second)` turns the head's choice into the text, byte for byte the generator's, and
refuses a fill the template doesn't allow; `Decompose` gives the head's targets for every gold reply (3,840 training
and 900 validation replies, all decomposed). A flat head over filled texts would need 42 classes on Pass 2 and could
not name a pair training lacks; this head can.

## 7. Data that stays out

- No external dataset. CLINC150 is not on PATHWAY §3.1's licence list, so it is not used for training, tuning or a
  held split. The owner's external rows are another language model's output and test material only (W1A reads them;
  this brick doesn't).
- No language-model data: every Pass 3 request, plan and reply comes from DORYN's generator and lexicon, with gold from
  the generator's annotations.
