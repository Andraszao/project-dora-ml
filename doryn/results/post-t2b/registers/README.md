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

`../plans/` holds the nine chosen models' `eval --plans` files and reports (validation, JSON mask, four threads,
2026-12-12), and `../plans/classified.json` is `classify.py`'s output over them: PATHWAY_NEXT §0.4's table.
