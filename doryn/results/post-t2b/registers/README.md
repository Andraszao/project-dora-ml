# Argument registers: the prototype measurement (2026-12-12)

PATHWAY_NEXT.md §2.6's figures. A Python prototype of the extractor's rules, run on T2b's generated train and
validation splits (never test). It is a measurement, not shipped code: the brick that builds registers must
reproduce these counts in C# before the next pass's data is generated.

```
G=data/generated   # from `doryn data`, in the T2b checkout
python3 -I extract.py $G/validation.jsonl --paths > validation-coverage.json
python3 -I extract.py $G/validation.jsonl > validation-coverage-no-paths.json
python3 -I extract.py $G/train.jsonl --paths > train-coverage.json
python3 -I rewrite.py $G/validation.jsonl      # gold plans in register form: bytes
python3 -I cands.py $G/validation.jsonl        # type-compatible registers at each reference
python3 -I classify.py $G/validation.jsonl $G/train.jsonl PLANS.json ...   # P failures in `eval --plans` files
```

The "spurious" counts in the coverage files are registers that the gold output doesn't use: none in P requests.
In U and O requests they are expected, because those replies are fixed text.

Added on 2026-12-13, when the C# brick was built (PATHWAY_NEXT §7, item 5), from the same splits:

```
python3 -I rewrite.py $G/validation.jsonl | sed '/^}$/q' > validation-rewrite.json   # rewrite.py's counts
python3 -I rewrite.py $G/train.jsonl | sed '/^}$/q' > train-rewrite.json
python3 -I plans_hash.py $G/validation.jsonl > validation-plans.json   # SHA-256 of the register-form plans and views
python3 -I plans_hash.py $G/train.jsonl > train-plans.json
```

Gate 6 (`RegisterCoverageTests`, `RegisterFormTests`) checks the C# extractor and the generator's register form
against these files. The views and every count agree. The plans agree except where a request holds one value in
two registers (a sum's number that is also its divisor: 15 validation and 42 training plans, listed in
`*-plans.json`): `rewrite.py` maps a literal to the last register holding its value, while the C# plan names the
register the annotation marks, as PATHWAY_NEXT §2.6 says. That changes which register a plan reads, never a byte
count or a result.

`../plans/` holds the nine chosen models' `eval --plans` files and reports (validation, JSON mask, four threads,
2026-12-12), and `../plans/classified.json` is `classify.py`'s output over them: PATHWAY_NEXT §0.4's table.
