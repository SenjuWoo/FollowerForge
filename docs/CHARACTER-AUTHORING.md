# Character authoring

A follower's character lives in her profile JSON next to her race, voice and placement: who she
is, what she says and when, what she remarks on as you travel, and how close she feels to you.
A person fills it in the app; an agent can write the JSON directly.

Everything here is optional. A profile without these fields loads and builds exactly as it did
before (the plugin bytes are pinned by `LegacyProfileBaselineTests`), and a follower without
commentary or affinity carries no script.

The complete worked example is [`examples/character-full.json`](examples/character-full.json).
It builds with `FollowerForge.Cli build --profile docs/examples/character-full.json --out <folder>`,
and `CharacterDepthTests` loads it, builds it and checks every record count quoted below.

## Shape

The profile gains three top-level objects. Enum values are written as their names
(`"Trigger": "PlayerTopic"`); FormKeys are written as `"FormKey": "<id>:<plugin>"`.

```jsonc
{
  "Name": "...", "PluginName": "...", "Race": { "FormKey": "013746:Skyrim.esm" }, ...,

  "Character":  { ... },   // who she is; feeds her journal
  "Dialogue":   { ... },   // what she says, and when (existing object, new fields)
  "Commentary": { ... },   // what she remarks on as things happen
  "Affinity":   { ... }    // how close she feels to you, 0..100
}
```

### Character

| Field | Type | Default | What it does |
|---|---|---|---|
| `Summary` | string | none | One line: who she is at a glance. Bold first line of her journal. |
| `Backstory` | string | none | Her story. Blank lines (`\n\n`) separate paragraphs. A journal is written only when this is set. |
| `Traits` | string[] | `[]` | Journal page "Who I am". |
| `Likes` | string[] | `[]` | Journal page "What I love". |
| `Dislikes` | string[] | `[]` | Journal page "What I cannot stand". |
| `SpeechStyle` | string | none | How she talks. For whoever writes her lines; not written to the plugin. |
| `Origin` | string | none | Where she comes from. Not written to the plugin. |
| `Motivation` | string | none | What she wants. Not written to the plugin. |
| `Secret` | string | none | Something she hides. Never printed anywhere; the validator fails the build if it reaches the journal. |
| `Tags` | string[] | `[]` | Free tags for sorting and search. |
| `GiveJournal` | bool | `true` | Put her journal in her inventory (only when `Backstory` is set). |

**Journal.** A book `<prefix>Journal` named "<Name>'s Journal" ("Agnis' Journal" for names ending
in s), one copy in her inventory. It copies Skyrim.esm's journal conventions: the low-poly journal
model `Clutter\Books\JournalLowPoly01.nif`, the `HighPolyJournal` inventory art, the `ITMNoteUp`
pick-up sound, the `VendorItemBook` keyword, value 5, weight 1, the handwritten font, bold
headings and a `[pagebreak]` before each list. `<`, `>` and `&` in your text are escaped; you can
still write `[pagebreak]` yourself.

### Dialogue lines

`Dialogue.Lines` keeps every field it had (`Text`, `Trigger`, `Emotion`, `EmotionValue`,
`Prompt`, `Context`) and gains three:

| Field | Type | Default | What it does |
|---|---|---|---|
| `Id` | string | none | A name other lines use to point at this one. |
| `FollowUps` | string[] | `[]` | Ids of player topics offered after she says this line (a dialogue tree). |
| `Responses` | ResponseLine[] | `[]` | Several sentences said in a row. Replaces `Text`/`Emotion`/`EmotionValue` when given. |

A `ResponseLine` is `{ "Text": "...", "Emotion": "Happy", "EmotionValue": 50 }`. All responses
belong to one INFO record, numbered 1, 2, 3 ..., and each gets its own voice file ending in
`_1.fuz`, `_2.fuz`, ... (one synthesis per response).

Lines with the same `Trigger` and `Prompt` are alternatives in one topic; the engine picks a line
whose conditions hold. Keep each response at 150 characters or fewer: that is the longest
subtitle Skyrim.esm uses (one of its 34,427 responses reaches 151).

**Dialogue trees.** A `PlayerTopic` line with an `Id` that some other line lists in `FollowUps`
is a follow-up: it does not appear in the dialogue menu on its own, it appears after she says a
line that lists it. Follow-ups may point backward or forward, and loops are fine. Under the hood
the INFO's link list (TCLT) names the follow-up topics, the follow-up topic joins the branch of the
conversation that reaches it, and a line with follow-ups does not end the conversation (no
Goodbye flag), so the next prompts can show. Only one line of a topic needs the `Id`.

Put follow-ups on player-topic lines, or on a `Hello` line to open a conversation with prompts.
That is where Skyrim.esm uses them: 4,226 player-topic INFOs and 6 greetings link follow-ups,
and no idle or combat line does. Follow-ups on any other trigger are written but warned about
(`DIALOGUE_FOLLOWUP_OUTSIDE_CONVERSATION`), because there is no open menu for the prompts.

```json
{ "Id": "about", "Trigger": "PlayerTopic", "Prompt": "Tell me about yourself.",
  "FollowUps": [ "war", "home" ],
  "Responses": [ { "Text": "Not much to tell." }, { "Text": "Ask me something real." } ] },
{ "Id": "war",  "Trigger": "PlayerTopic", "Prompt": "Did you fight in the war?", "Text": "For coin." },
{ "Id": "home", "Trigger": "PlayerTopic", "Prompt": "Where is home?", "Text": "Riften.", "FollowUps": [ "war" ] }
```

### Line conditions (`Context`)

Every dialogue line and every commentary line takes a `Context`. All the fields you set must hold
at once (AND). Each one becomes a condition on the line's INFO record, using the function and the
run-on target Skyrim.esm's own lines use for the same question.

| Field | Type | Condition written | Holds when |
|---|---|---|---|
| `LocationKeyword` | FormKey | `LocationHasKeyword` = 1 | her location has the keyword (`LocTypeDungeon` `0130DB`, `LocTypeInn` `01CB87`, `LocTypeCity` `013168` ...) |
| `Time` | TimeOfDay | `GetCurrentTime` range | Day 06-20, Night 20-06 (two conditions joined by OR), Dawn 05-08, Dusk 18-21 |
| `Location` | FormKey | `GetInCurrentLoc` = 1 | she is in that location (`RiftenLocation` `018A58`) |
| `Interior` | bool | `IsInInterior` | she is indoors (true) or outdoors (false) |
| `Weather` | WeatherKind | `IsRaining` / `IsSnowing` | Rain, Snow, or Clear (neither) |
| `PlayerSneaking` | bool | `IsSneaking` on the player | the player is (not) sneaking |
| `PlayerWeaponDrawn` | bool | `IsWeaponOut` on the player | weapon or spell out (>= 1), or sheathed (= 0) |
| `PlayerHealthBelowPercent` | int 1-100 | `GetActorValuePercent Health` on the player | player health under that percentage |
| `FollowerHealthBelowPercent` | int 1-100 | `GetActorValuePercent Health` on her | her health under that percentage |
| `InCombat` | bool | `IsInCombat` on her | she is (not) fighting |
| `MinAffinity` / `MaxAffinity` | int | `GetFactionRank` of her affinity faction | affinity at least / at most the value |
| `QuestCompleted` | FormKey | `GetQuestCompleted` = 1 | the quest is finished (`MQ103` `0D0800`) |
| `QuestStageDone` | `{ "Quest": FormKey, "Stage": int }` | `GetStageDone` = 1 | that stage has been set (`MQ104` stage 160) |
| `PlayerRace` | FormKey | `GetPCIsRace` = 1 | the player is that race (`KhajiitRace` `013745`) |
| `PlayerIsFemale` | bool | `GetPCIsSex` | the player is female (true) or male (false) |
| `RelationshipRankAtLeast` | RelationshipRank | `GetRelationshipRank` toward the player | her relationship rank with the player is at least this close |
| `IsFollowing` | bool | `GetFactionRank CurrentFollowerFaction` | she is (not) your follower right now |
| `ChancePercent` | int 1-99 | `GetRandomPercent` < n | n percent of the times it is checked |
| `OncePerGame` | bool | Say Once flag | she says it once per playthrough |
| `CooldownHours` | number | the INFO's reset hours | after saying it, wait that many game hours before it can play again |

Notes:

- The health conditions compare a 0-1 fraction, as vanilla does: `30` becomes `< 0.30`.
- `RelationshipRankAtLeast: "Friend"` means Friend, Confidant, Ally or Lover. The game's scale runs
  4 Lover .. 0 Acquaintance .. -4 Archnemesis; the profile's enum runs the other way and is
  converted.
- `MinAffinity`/`MaxAffinity` create the affinity faction even with affinity off; she then stays
  at `Affinity.Start` forever and the validator warns (`AFFINITY_OFF_BUT_USED`).
- Every line in the plugin is also gated on her (`GetIsID` on the dialogue quest), so stock voice
  types never put her lines in another NPC's mouth.

### Commentary

```jsonc
"Commentary": {
  "AmbientIntervalMinutes": 120,  // game minutes between ambient checks (10..1440)
  "CooldownSeconds": 90,          // real seconds between any two remarks
  "PlayerLowHealthPercent": 30,   // PlayerLowHealth fires under this
  "MaxDistance": 2048,            // she stays quiet farther than this from you (game units)
  "Lines": [
    { "Event": "CombatWon", "Text": "That all of them?" },
    { "Event": "LocationEntered", "Text": "Ale first.", "Context": { "LocationKeyword": { "FormKey": "01CB87:Skyrim.esm" } } }
  ]
}
```

A `CommentaryLine` has `Event`, then the same `Text`, `Emotion`, `EmotionValue`, `Responses` and
`Context` as a dialogue line. Each event with lines becomes one topic; the engine picks one of its
lines whose conditions hold (all are flagged Random).

The `FF_Commentary` script notices the events and plays the topic. What sets each one off:

| Event | When |
|---|---|
| `LocationEntered` | the player moves into a different location while she follows (3 s after arrival) |
| `LocationDiscoveredFirstTime` | the first time she enters a location with you; remembered in the save. Places you visited before installing count as new. Wins over `LocationEntered`. |
| `FastTravelArrived` | you arrive by fast travel (replaces the location remark for that trip) |
| `PlayerSleepEnded` | you wake up |
| `PlayerLevelUp` | your level went up since her last check (checked on each location change and each ambient tick) |
| `CombatWon` | a fight of at least 4 seconds ended and she never went down in it |
| `PlayerLowHealth` | during a fight your health drops under `PlayerLowHealthPercent`; once per fight |
| `Ambient` | every `AmbientIntervalMinutes` of game time, unless you are sneaking |
| `DawnBroke` | 06:00 passed since the last tick |
| `NightFell` | 20:00 passed since the last tick |
| `AffinityRankUp` | her affinity crossed one of the `Thresholds` upward |
| `Recruited` | she just became your follower (after the conversation closes) |
| `Dismissed` | you just dismissed her (after the conversation closes) |

Rules for every remark: she must be loaded, alive, not bleeding out, within `MaxDistance`, not in
a menu or in conversation, and (except `PlayerLowHealth`) neither of you in combat. Every event
except `Recruited` and `Dismissed` needs her to be following. `CooldownSeconds` applies to all
of them except `Recruited`, `Dismissed` and `AffinityRankUp`. One remark per tick at most; the
rarer event wins (a level-up over a first visit over a plain location change). The cooldown starts
when the script asks her to speak, even if none of the topic's lines passed its conditions.

### Affinity

```jsonc
"Affinity": {
  "Enabled": true,
  "Start": 10,               // 0..Max
  "Max": 100,                // 1..100
  "PerCombatWon": 1,
  "PerDayTogether": 2,       // once per game day on which she is following
  "PerLevelUp": 3,
  "PerLocationDiscovered": 1,
  "Thresholds": [ { "Name": "Stranger", "Rank": 0 }, { "Name": "Companion", "Rank": 25 },
                  { "Name": "Trusted", "Rank": 50 }, { "Name": "Devoted", "Rank": 80 } ]
}
```

Affinity is her rank in a private faction `<prefix>Affinity`; she is a member from the start at
`Start`. The script raises it and it never goes down. `Max` above 100 is capped
(`AFFINITY_MAX_CAPPED`): a faction rank is a signed byte. Crossing a threshold upward fires
`AffinityRankUp`; gate those lines with `MinAffinity`/`MaxAffinity` to say something different at
each level. Affinity works without any commentary lines; the script is attached either way.

## What gets built

For the worked example (`examples/character-full.json`):

| Record | Count | Why |
|---|---|---|
| Dialogue quest `<prefix>Dialogue` | 1 | holds every topic; `GetIsID` gate |
| Dialogue topics | 27 | one per trigger + prompt pair |
| Commentary topics `<prefix>Cmt<Event>` | 13 | one per event with lines |
| INFO records | 51 | 33 dialogue lines + 18 commentary lines |
| Voice files | 53 | two lines have two responses each |
| Branches | 16 | 3 menu topics + 13 commentary branches; the follow-ups join their conversation's branch |
| Commentary quest `<prefix>Commentary` | 1 | two forced aliases (her and the player), `FF_Commentary` on each |
| Faction `<prefix>Affinity` | 1 | affinity |
| Form list `<prefix>Visited` | 1 | places she has been with you (empty in the plugin) |
| Book `<prefix>Journal` | 1 | in her inventory |

`<prefix>` is `FF_` + `EditorIdPrefix` (or her name, letters and digits only) + `_`.

The commentary quest is started by the SEQ file like the dialogue quest, so it runs in an existing
save. The records a save holds on to (faction, list, quest, journal) are allocated before any
dialogue, so adding or removing a line never moves them.

## Validation

`FollowerValidator` re-opens the written plugin and runs these checks. Warnings do not stop a build.

| Code | Severity | Meaning |
|---|---|---|
| `DIALOGUE_TOPIC_NO_PROMPT` | warning | a player topic has no prompt; it is left out |
| `DIALOGUE_LINE_EMPTY` | warning | a line has no text |
| `DIALOGUE_TEXT_TOO_LONG` | warning | a response is over 150 characters |
| `DIALOGUE_CONDITION_RANGE` | warning | a percentage outside its range, or `MinAffinity` above `MaxAffinity` |
| `DIALOGUE_DUPLICATE_ID` | warning | two lines share an id; follow-ups go to the first |
| `DIALOGUE_FOLLOWUP_UNKNOWN` | warning | a follow-up names an id no line has |
| `DIALOGUE_FOLLOWUP_NOT_A_TOPIC` | warning | a follow-up points at something that is not a player topic with a prompt |
| `DIALOGUE_FOLLOWUP_UNREACHABLE` | warning | a follow-up is reachable only from follow-ups nothing starts |
| `DIALOGUE_FOLLOWUP_OUTSIDE_CONVERSATION` | warning | follow-ups on a line that is neither a player topic nor a greeting |
| `AFFINITY_OFF_BUT_USED` | warning | lines read affinity but affinity is off |
| `AFFINITY_RANKUP_WITHOUT_AFFINITY` | warning | rank-up lines with affinity off |
| `AFFINITY_MAX_CAPPED` | warning | `Max` above 100 |
| `DIALOGUE_TOPIC_EMPTY` | error | a topic was written with no lines |
| `DIALOGUE_FOLLOWUP_NOT_LINKED` | error | a follow-up topic is missing, a menu entry, or linked from nothing |
| `COMMENTARY_QUEST_INVALID` | error | the commentary quest, its aliases or its scripts are not wired as the script expects |
| `COMMENTARY_TOPIC_MISSING` | error | an event has lines but the script has no topic for it |
| `AFFINITY_FACTION_MISSING` | error | affinity is used but the faction or her membership is missing |
| `JOURNAL_NOT_WRITTEN` | error | a journal was asked for but is not in her inventory |
| `JOURNAL_PRINTS_SECRET` | error | the journal text contains her secret |

The build also reports `COMMENTARY_EXPERIMENTAL` when it packages the script, and
`SCRIPTED_FOLLOWER` lists the commentary quest among the scripted records.

## Value lists

Generated from the code; `CharacterAuthoringDocTests` fails when an enum and this list disagree.

`DialogueTrigger`:
<!-- enum:DialogueTrigger -->
Hello, Goodbye, Idle, PlayerTopic, EnteringCombat, LeavingCombat, Taunt, Attack, PowerAttack, Block, Hurt, Bleedout, Death, Flee, Bash, NormalToAlert, AlertIdle, AlertToCombat, AlertToNormal, LostIdle, CombatToLost, LostToCombat, LostToNormal, DetectFriendDie, ObserveCombat, NoticeCorpse, PlayerShout, PlayerInIronSights
<!-- /enum -->

The codes and provenance for each trigger are in [DIALOGUE-SUBTYPES.md](DIALOGUE-SUBTYPES.md).

`CommentaryEvent`:
<!-- enum:CommentaryEvent -->
LocationEntered, LocationDiscoveredFirstTime, FastTravelArrived, PlayerSleepEnded, PlayerLevelUp, CombatWon, PlayerLowHealth, Ambient, DawnBroke, NightFell, AffinityRankUp, Recruited, Dismissed
<!-- /enum -->

`LineEmotion`:
<!-- enum:LineEmotion -->
Neutral, Anger, Disgust, Fear, Sad, Happy, Surprise, Puzzled
<!-- /enum -->

`TimeOfDay`:
<!-- enum:TimeOfDay -->
Any, Day, Night, Dawn, Dusk
<!-- /enum -->

`WeatherKind`:
<!-- enum:WeatherKind -->
Any, Clear, Rain, Snow
<!-- /enum -->

`RelationshipRank` (closest first):
<!-- enum:RelationshipRank -->
Lover, Ally, Confidant, Friend, Acquaintance, Rival, Foe, Enemy, Archnemesis
<!-- /enum -->

## Not yet confirmed in game

The records are checked by reading the written plugin back, and the script compiles against the
base-game sources, but these behaviours have not been watched in a running game yet: the exact
moment each commentary event fires, how Say picks between Random lines, follow-up prompts
appearing after a line, and the journal's page layout.
