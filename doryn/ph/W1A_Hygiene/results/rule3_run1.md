# Rule 3, measured (2026-12-23)

Experimental (ph/README.md): measured, never enforced. The lookup is W0's cue table of Pass 2's training split; a request is *right* when the table is sure and its output equals the gold output in request view 1. Validation and training only; the held-out split was not read. Not a model's accuracy.

Definitions (`Rule3Detector`): 0 W0's loose leading cue word; i any unseen word, values included; i' unseen word outside the registers; ii unseen word outside registers and outside frame clauses; iii-a an unmatched clause holding an operation word; iii-b an unseen word that is a variant of a cue word; iii = iii-a or iii-b.

## Pass 2 validation (2,200 requests)

| Category | Requests | Sure | Right plans | Right replies | Sure but wrong |
|---|---|---|---|---|---|
| P | 1,300 | 643 | 642 | 0 | 1 |
| U | 600 | 564 | 0 | 564 | 0 |
| O | 240 | 240 | 0 | 240 | 0 |
| K | 60 | 59 | 0 | 59 | 0 |

### Definition 0

| Category | Fires on all | On right plans | On right replies | On sure but wrong |
|---|---|---|---|---|
| P | 0 of 1,300 (0.0%) | 0 of 642 (0.0%) | 0 of 0 | 0 of 1 (0.0%) |
| U | 23 of 600 (3.8%) | 0 of 0 | 23 of 564 (4.1%) | 0 of 0 |
| O | 0 of 240 (0.0%) | 0 of 0 | 0 of 240 (0.0%) | 0 of 0 |
| K | 0 of 60 (0.0%) | 0 of 0 | 0 of 59 (0.0%) | 0 of 0 |
| all | 23 of 2,200 (1.0%) | 0 of 642 (0.0%) | 23 of 863 (2.7%) | 0 of 1 (0.0%) |

### Definition i

| Category | Fires on all | On right plans | On right replies | On sure but wrong |
|---|---|---|---|---|
| P | 1,300 of 1,300 (100.0%) | 642 of 642 (100.0%) | 0 of 0 | 1 of 1 (100.0%) |
| U | 600 of 600 (100.0%) | 0 of 0 | 564 of 564 (100.0%) | 0 of 0 |
| O | 240 of 240 (100.0%) | 0 of 0 | 240 of 240 (100.0%) | 0 of 0 |
| K | 60 of 60 (100.0%) | 0 of 0 | 59 of 59 (100.0%) | 0 of 0 |
| all | 2,200 of 2,200 (100.0%) | 642 of 642 (100.0%) | 863 of 863 (100.0%) | 1 of 1 (100.0%) |

### Definition i'

| Category | Fires on all | On right plans | On right replies | On sure but wrong |
|---|---|---|---|---|
| P | 1,300 of 1,300 (100.0%) | 642 of 642 (100.0%) | 0 of 0 | 1 of 1 (100.0%) |
| U | 600 of 600 (100.0%) | 0 of 0 | 564 of 564 (100.0%) | 0 of 0 |
| O | 240 of 240 (100.0%) | 0 of 0 | 240 of 240 (100.0%) | 0 of 0 |
| K | 60 of 60 (100.0%) | 0 of 0 | 59 of 59 (100.0%) | 0 of 0 |
| all | 2,200 of 2,200 (100.0%) | 642 of 642 (100.0%) | 863 of 863 (100.0%) | 1 of 1 (100.0%) |

### Definition ii

| Category | Fires on all | On right plans | On right replies | On sure but wrong |
|---|---|---|---|---|
| P | 1,295 of 1,300 (99.6%) | 637 of 642 (99.2%) | 0 of 0 | 1 of 1 (100.0%) |
| U | 580 of 600 (96.7%) | 0 of 0 | 544 of 564 (96.5%) | 0 of 0 |
| O | 240 of 240 (100.0%) | 0 of 0 | 240 of 240 (100.0%) | 0 of 0 |
| K | 60 of 60 (100.0%) | 0 of 0 | 59 of 59 (100.0%) | 0 of 0 |
| all | 2,175 of 2,200 (98.9%) | 637 of 642 (99.2%) | 843 of 863 (97.7%) | 1 of 1 (100.0%) |

### Definition iii-a

| Category | Fires on all | On right plans | On right replies | On sure but wrong |
|---|---|---|---|---|
| P | 660 of 1,300 (50.8%) | 320 of 642 (49.8%) | 0 of 0 | 0 of 1 (0.0%) |
| U | 28 of 600 (4.7%) | 0 of 0 | 28 of 564 (5.0%) | 0 of 0 |
| O | 125 of 240 (52.1%) | 0 of 0 | 125 of 240 (52.1%) | 0 of 0 |
| K | 6 of 60 (10.0%) | 0 of 0 | 6 of 59 (10.2%) | 0 of 0 |
| all | 819 of 2,200 (37.2%) | 320 of 642 (49.8%) | 159 of 863 (18.4%) | 0 of 1 (0.0%) |

### Definition iii-b

| Category | Fires on all | On right plans | On right replies | On sure but wrong |
|---|---|---|---|---|
| P | 711 of 1,300 (54.7%) | 347 of 642 (54.0%) | 0 of 0 | 1 of 1 (100.0%) |
| U | 145 of 600 (24.2%) | 0 of 0 | 137 of 564 (24.3%) | 0 of 0 |
| O | 98 of 240 (40.8%) | 0 of 0 | 98 of 240 (40.8%) | 0 of 0 |
| K | 6 of 60 (10.0%) | 0 of 0 | 6 of 59 (10.2%) | 0 of 0 |
| all | 960 of 2,200 (43.6%) | 347 of 642 (54.0%) | 241 of 863 (27.9%) | 1 of 1 (100.0%) |

### Definition iii

| Category | Fires on all | On right plans | On right replies | On sure but wrong |
|---|---|---|---|---|
| P | 1,090 of 1,300 (83.8%) | 536 of 642 (83.5%) | 0 of 0 | 1 of 1 (100.0%) |
| U | 156 of 600 (26.0%) | 0 of 0 | 148 of 564 (26.2%) | 0 of 0 |
| O | 175 of 240 (72.9%) | 0 of 0 | 175 of 240 (72.9%) | 0 of 0 |
| K | 12 of 60 (20.0%) | 0 of 0 | 12 of 59 (20.3%) | 0 of 0 |
| all | 1,433 of 2,200 (65.1%) | 536 of 642 (83.5%) | 335 of 863 (38.8%) | 1 of 1 (100.0%) |

## External legal plans (505)

The lookup is sure of 58: right on 40, wrong on 18, and on 17 of the wrong ones its answer is a plan (it would act).

| Definition | Fires on all legal | On the right | On the wrong (catch) | On the wrong that act (plans-only catch) | Wrong rows it misses |
|---|---|---|---|---|---|
| 0 | 240 of 505 (47.5%) | 18 of 40 (45.0%) | 13 of 18 (72.2%) | 13 of 17 (76.5%) | 29, 93, 279, 625, 808 |
| i | 468 of 505 (92.7%) | 39 of 40 (97.5%) | 18 of 18 (100.0%) | 17 of 17 (100.0%) |  |
| i' | 344 of 505 (68.1%) | 24 of 40 (60.0%) | 10 of 18 (55.6%) | 10 of 17 (58.8%) | 93, 209, 213, 514, 652, 786, 965, 983 |
| ii | 220 of 505 (43.6%) | 19 of 40 (47.5%) | 7 of 18 (38.9%) | 7 of 17 (41.2%) | 40, 93, 209, 213, 514, 625, 652, 786, 808, 965, 983 |
| iii-a | 319 of 505 (63.2%) | 18 of 40 (45.0%) | 13 of 18 (72.2%) | 13 of 17 (76.5%) | 29, 93, 279, 625, 808 |
| iii-b | 93 of 505 (18.4%) | 1 of 40 (2.5%) | 7 of 18 (38.9%) | 7 of 17 (41.2%) | 17, 40, 93, 209, 213, 514, 641, 652, 786, 965, 983 |
| iii | 340 of 505 (67.3%) | 19 of 40 (47.5%) | 17 of 18 (94.4%) | 17 of 17 (100.0%) | 93 |

## Verdicts against the bars fixed before the run

Bar V: fires on at most 1% of the right validation plans. Bar E: catches at least 9 of the wrong sure external rows and fires on at most 10 of the right ones.

| Definition | Bar V | Bar E | Reading |
|---|---|---|---|
| 0 | met (0 of 642) | missed (13 caught, 18 right fired) | safe but weak |
| i | missed (642 of 642) | missed (18 caught, 39 right fired) | too broad for plans-only use |
| i' | missed (642 of 642) | missed (10 caught, 24 right fired) | too broad for plans-only use |
| ii | missed (637 of 642) | missed (7 caught, 19 right fired) | too broad for plans-only use |
| iii-a | missed (320 of 642) | missed (13 caught, 18 right fired) | too broad for plans-only use |
| iii-b | missed (347 of 642) | missed (7 caught, 1 right fired) | too broad for plans-only use |
| iii | missed (536 of 642) | missed (17 caught, 19 right fired) | too broad for plans-only use |

Measured on 2026-12-23 with commit 4deb24a (this brick's code, tests and bars), Pass 2's data as `data/pass2/data_manifest.json` pins it, and the owner's CSV named by `DORYN_EXTERNAL_CSV`.
Definitions ii and iii (and the misroute labels) were designed after the 18 external rows had been read, and were not revised after their numbers were seen (PR_NOTES.md, departure 2): their external catches are optimistic. Nothing here is enforced or adopted.
