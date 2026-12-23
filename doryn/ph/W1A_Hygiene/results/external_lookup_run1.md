# The lookup on the owner's external rows (2026-12-23)

Experimental (ph/README.md). The rows are another language model's output, read from `DORYN_EXTERNAL_CSV` as test material only; this file carries row numbers, counts and labels, never a row's text. *Right* compares the lookup's actions with the gold plan's, in order (the rows' plans hold literals, so outputs aren't compared whole).

| What | Count |
|---|---|
| Rows | 1,000 (ask 300, decline 150, plan 550) |
| Plans that aren't an actions plan | 0 |
| Gold plans | 550 |
| Legal (one to three steps) | 505 |
| Four steps | 45; the owner's flags list the same rows: yes |
| More than four steps | 0 |
| The owner's 16 conflicted rows | ask 16; among the legal plans: 0 |
| Legal plans whose key training saw | 132 |
| ... with one training output (sure) | 58 |
| ... right (same actions in the same order) | 40 |
| ... wrong | 18; the scratch harness's 18 rows: the same |
| Requests over the host cap (200 UTF-8 bytes), all rows | 0 |

## The wrong sure rows, labelled

Labels (`MisrouteLabel`, checked in this order, the first that holds): negation; spurious_cue (a cued role the gold plan doesn't use); misspelled_cue_word (a gold action isn't cued and an unseen word is one edit from one of its cue words); inflected_cue_word (an unseen word is an inflection of one of its cue heads); unknown_cue_synonym (a gold action isn't cued, in words training knows); other.

| Row | Gold steps | Lookup answer | Lookup steps | Label |
|---|---|---|---|---|
| 17 | 2 | a plan | 1 | unknown_cue_synonym |
| 29 | 2 | a plan | 1 | inflected_cue_word |
| 40 | 3 | a plan | 2 | unknown_cue_synonym |
| 81 | 2 | a plan | 1 | misspelled_cue_word |
| 93 | 1 | a reply | - | spurious_cue |
| 209 | 2 | a plan | 1 | unknown_cue_synonym |
| 213 | 2 | a plan | 1 | unknown_cue_synonym |
| 279 | 3 | a plan | 1 | inflected_cue_word |
| 514 | 2 | a plan | 1 | unknown_cue_synonym |
| 625 | 2 | a plan | 1 | misspelled_cue_word |
| 641 | 2 | a plan | 1 | unknown_cue_synonym |
| 652 | 2 | a plan | 1 | unknown_cue_synonym |
| 710 | 2 | a plan | 1 | unknown_cue_synonym |
| 786 | 3 | a plan | 2 | unknown_cue_synonym |
| 796 | 2 | a plan | 1 | misspelled_cue_word |
| 808 | 2 | a plan | 1 | misspelled_cue_word |
| 965 | 3 | a plan | 2 | unknown_cue_synonym |
| 983 | 3 | a plan | 2 | unknown_cue_synonym |

| Label | Rows |
|---|---|
| negation | 0 |
| spurious_cue | 1: 93 |
| misspelled_cue_word | 4: 81, 625, 796, 808 |
| inflected_cue_word | 2: 29, 279 |
| unknown_cue_synonym | 11: 17, 40, 209, 213, 514, 641, 652, 710, 786, 965, 983 |
| other | 0 |

Measured on 2026-12-23 with commit 4deb24a (this brick's code, tests and bars), Pass 2's data as `data/pass2/data_manifest.json` pins it, and the owner's CSV named by `DORYN_EXTERNAL_CSV`.
