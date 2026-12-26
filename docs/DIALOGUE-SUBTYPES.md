# Dialogue trigger subtypes

Every `DialogueTrigger` becomes a DIAL record with three fields: a category, a subtype number
(DATA) and a four-character subtype code (SNAM). The engine picks the topic by the code, so the
code is what has to be right. The pairs below are what the compiler writes
(`DialogueCompiler.Shape`) and how each one was confirmed.

## Why not just read Skyrim.esm

Skyrim.esm and the DLC masters carry subtype numbers that do not match their own codes for most
topics: the stored DATA value is off by six (an older numbering). Mutagen's `SubtypeEnum` follows
the current numbering. Copying the number from a vanilla topic would therefore write a pair the
Creation Kit never writes.

So the reference is plugins saved by the Creation Kit, which re-saves both fields consistently.
Each pair was counted across every CK-authored plugin in an installed mod library, and the
vanilla masters are cited where they hold a record with the same consistent pair. Both the code
and the enum name agree in every row; no pair was derived from the enum alone.

## The pairs

Columns: the trigger in the profile, the code (SNAM), the category and Mutagen subtype written,
the DATA value the CK writes for it, how many CK-authored topics in how many plugins carry that
exact pair, and how many Skyrim.esm INFOs use the code (all / open to FemaleEvenToned or
MaleEvenToned, i.e. not tied to another voice).

### Added in 4.0.0

| Trigger | Code | Category | Subtype | DATA | CK topics / plugins | Skyrim.esm INFOs |
|---|---|---|---|---|---|---|
| Flee | FLEE | Combat | Flee | 30 | 50 / 22 | 36 / 27 |
| Bash | BASH | Combat | Bash | 28 | 44 / 20 | 19 / 12 |
| NormalToAlert | NOTA | Detection | NormalToAlert | 57 | 106 / 31 | 47 / 17, plus 3 at the consistent 57 |
| AlertIdle | ALIL | Detection | AlertIdle | 55 | 91 / 18 | 45 / 14 |
| AlertToCombat | ALTC | Detection | AlertToCombat | 58 | 103 / 31 | 88 / 42 |
| AlertToNormal | ALTN | Detection | AlertToNormal | 60 | 87 / 18 | 26 / 14, plus 2 at the consistent 60 |
| LostIdle | LOIL | Detection | LostIdle | 56 | 88 / 16 | 39 / 19 |
| CombatToLost | COLO | Detection | CombatToLost | 62 | 95 / 22 | 38 / 16 |
| LostToCombat | LOTC | Detection | LostToCombat | 64 | 92 / 21 | 51 / 13, plus 3 at the consistent 64 |
| LostToNormal | LOTN | Detection | LostToNormal | 63 | 82 / 12 | 24 / 16 |
| DetectFriendDie | DFDA | Detection | DetectFriendDie | 65 | 28 / 10 | 10 / 6 |
| ObserveCombat | OBCO | Misc | ObserveCombat | 75 | 22 / 12 | 25 / 25 |
| NoticeCorpse | NOTI | Misc | NoticeCorpse | 76 | 81 / 24 | 30 / 18 stale, plus 21 / 21 at the consistent 76 |
| PlayerShout | PCSH | Misc | PlayerShout | 93 | 20 / 17 | 41 / 30 |
| PlayerInIronSights | PIRN | Misc | PlayerInIronSights | 99 | 53 / 6 | 16 / 16 |

Dragonborn.esm also holds records with the consistent pair for NOTA (57), ALTN (60), LOTC (64),
NOTI (76) and PIRN (99).

### Already shipped before 4.0.0

These were confirmed against shipped follower mods when they were added (Hello, Goodbye, Idle and
Custom from one follower, the combat set from another), and the CK corpus agrees with every DATA
value listed:

| Trigger | Code | Category | DATA |
|---|---|---|---|
| Hello | HELO | Misc | 79 |
| Goodbye | GBYE | Misc | 78 |
| Idle | IDLE | Misc | 94 |
| PlayerTopic | CUST | Topic | Custom (not re-counted) |
| EnteringCombat | NOTC | Detection | 59 |
| LeavingCombat | COTN | Detection | 61 |
| Taunt | TAUT | Combat | 36 |
| Attack | ATCK | Combat | 26 |
| PowerAttack | POAT | Combat | 27 |
| Block | BLOC | Combat | 35 |
| Hurt | HIT_ | Combat | 29 |
| Bleedout | BLED | Combat | 31 |
| Death | DETH | Combat | 33 |

Until 4.1.0, NOTC and COTN were written with category Combat (3). Skyrim.esm stores Detection (5) in
all 40 of its topics with these codes, and Mutagen 0.55 writes Detection, so 4.1.1 does too.

## Commentary topics

Event commentary (`CommentarySpec`) does not use a trigger. Each event gets a Topic/Custom/CUST
topic with no name, in a branch of its own that is not top-level, and the FF_Commentary script
plays it with `Say`. That is the shape of 9 of the 14 DIAL records Skyrim.esm's own scripts pass
to `Say` (for example `WESharedDialoguePrisonerSetFree`); every CUST topic in Skyrim.esm has a
branch.

## Tests

- `CharacterDepthTests.Dialogue_NewTrigger_WritesTheCodeAndEnumPairTheCkWrites` writes each new
  trigger, reads the plugin back and checks code, subtype and category.
- `CharacterDepthSkyrimFactsTests` confirms each new code exists in the installed Skyrim.esm (it
  prints NOT RUN when no game is installed).
