# Reply drafts for the mod page comments (4.0.0)

Paste as needed. Nothing here has been confirmed in game yet; the replies say so.

**Physics hair behaves wrongly / face stretches with an SMP head**
4.0.0 fixes what I could trace: when Faster HDT-SMP is running, RaceMenu exports the head with renamed, flattened bones and without the physics link, and the follower then has nothing for the physics to hold on to. The build now restores all three from the original hair and head meshes and lists what it did in the build report (lines starting FACEGEN_SMP). Rebuild her from Home and tell me if it still happens, with those report lines.

**Only a few places to choose from, almost none from the base game / no farms**
Fixed in 4.0.0. The place scan skipped Skyrim.esm and the DLC and refused outdoor cells. It now reads them, plus map markers and door arrival points, and every place has a category you can filter by (inn, farm, city, player home and so on). A large load order goes from under 200 places to about 4,000. Press Rescan on the Place page once.

**Hair is grey or purple / low resolution / blocky**
Two changes in 4.0.0. The hair tint inside the exported head is now written from your preset; before, it was never written, so the head and the NPC could disagree on colour. And when a hair texture does not resolve, the report names the file and the mod that should provide it. A purple or untextured hair almost always means that mod's textures are not installed for the follower. Rebuild and check the report.

**She is level 100+ / far above my level**
That was a bug before 3.8.0: the level multiplier was stored 16.96 times too high. Followers built since then are fine. Open Home and press Rebuild on her, or use Repair a plugin if you only have the .esp.

**She runs on the spot**
Followers built before 3.8.0 carry a speed multiplier of 0. Rebuild or Repair fixes it. If it still happens on a fresh build, tell me what she is wearing; one report came down to a pair of boots.

**More personality, lines for places and situations, an AI writing her lines**
4.0.0 adds a Story & lines page: a character sheet, lines with conditions (where, when, weather, how well she knows you), follow-up choices, remarks on events like arriving somewhere or winning a fight, and affinity. "Copy authoring brief" puts everything a chat assistant needs on the clipboard, and Import brings the lines back. The command line can do the whole thing unattended.

**Warpaint or overlays show as a black face / a rendered preview / other languages**
Not in 4.0.0. Overlays do not transfer into a plugin yet; the build warns when a preset uses them. Preview and translation are on the list.
