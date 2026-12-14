# Argument registers on Pass 2's data: the prototype's run (2026-12-14)

PATHWAY §12's entry of 2026-12-14 ("The extractor check"): the Python prototype in
[`../../post-t2b/registers/`](../../post-t2b/registers/), unchanged, run once on Pass 2's generated train and
validation splits (never test), right after `doryn data write --pass 2`. Its output is in this folder, and gate 6
(`Pass2DataTests`) compares the C# extractor and register form with it, as `RegisterCoverageTests` and
`RegisterFormTests` do on T2b's.

```
cd results/post-t2b/registers     # the prototype imports its own modules from the current folder
G=../../../data/generated/pass2   # from `doryn data write --pass 2`
python3 -I extract.py $G/validation.jsonl --paths > validation-coverage.json
python3 -I extract.py $G/validation.jsonl > validation-coverage-no-paths.json
python3 -I extract.py $G/train.jsonl --paths > train-coverage.json
python3 -I rewrite.py $G/validation.jsonl | sed '/^}$/q' > validation-rewrite.json
python3 -I rewrite.py $G/train.jsonl | sed '/^}$/q' > train-rewrite.json
python3 -I plans_hash.py $G/validation.jsonl > validation-plans.json
python3 -I plans_hash.py $G/train.jsonl > train-plans.json
```

(The outputs were written to a scratch folder and copied here.)

- The prototype read every example, K and conflict included: K is one more category in `categories`, and its
  registers count as spurious, as U's and O's do, because their replies are fixed text.
- The C# reproduces every count and every view. It reproduces every plan but those whose request holds one value in
  two registers, a summed number that is also k: 22 validation plans (`sum-scale` 4, `sum-scale-prefix` 3,
  `rev-sum-scale` 5, `rev-sum-scale-prefix` 10) and 86 training plans (20, 22, 22 and 22; the 42 of T2b's training
  split are among them). As on T2b's data, `rewrite.py` maps a literal to the last register holding its value, and
  the C# plan names the register the annotation marks. That changes which register a plan reads, never a byte count
  or a result.
- Coverage on Pass 2's validation: in 1,000 of its 1,300 P requests every literal is a register; in 240 only a
  closed-set separator name is left, and in 60 an expression is left to copy (`eval`, `eval-prefix` and
  `rev-eval-prefix`, 20 each): an arithmetic run is never a register.
