# The host cap, counted (2026-12-23)

`HostCapGuard`: a new host policy (the engine has none). A request over 200 UTF-8 bytes (`DataGenerator.MaxRequestBytes`, the generator's bound) is answered with one fixed question, never cut short and never an exception.

| Requests | Over the cap |
|---|---|
| Pass 2 training (24,640) | 0 |
| Pass 2 validation (2,200) | 0 |
| External rows (1,000) | 0 |

Measured on 2026-12-23 with commit 4deb24a (this brick's code, tests and bars), Pass 2's data as `data/pass2/data_manifest.json` pins it, and the owner's CSV named by `DORYN_EXTERNAL_CSV`.
