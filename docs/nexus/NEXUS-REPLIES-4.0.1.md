# Reply drafts for the mod page comments (4.0.1)

Paste as needed. Nothing here has been confirmed in game yet; the replies say so.

**Skin colour changed to a default / warpaint and tints look wrong**
Fixed in 4.0.1. RaceMenu saves tint layers by slot in your race's tint-mask list (slot 0 is the skin tone), but the plugin needs each mask's own index; 4.0.0 wrote the slot number directly, so the skin tone and war paint landed on the wrong masks and the face fell back to a default tone. The build now reads her race's tint-mask list and maps every layer, and the face lighting colour keeps your skin tone. Rebuild her from Home (or Rebuild in the command line) so the plugin gets the corrected values. Please tell me if it still happens, with her race and whether it is a High Poly Head preset.

**Hair is darker than in RaceMenu / the preview**
Fixed in 4.0.1. The hair tint inside the exported head mesh holds twice the RGB value of the HairColor record (vanilla heads store it that way); 4.0.0 wrote the preset's value once, so every preset's hair came out half as bright. The build now writes the doubled value. Rebuild her so the head mesh is regenerated with the new tint.

**High Poly Head follower has the race's default face texture / a neck seam**
Likely fixed in 4.0.1. Some RaceMenu presets leave out the complexion field (`headTexture`) while still listing the face texture files. 4.0.0 then left the NPC on her race's default complexion. 4.0.1 stores the textures of every TextureSet and matches the preset's `faceTextures` paths to the installed record when the complexion field is missing, then pins it on the follower. The build report says "matched by its face texture paths" when this happens. Rebuild her and check the report. If it still shows the wrong texture, make sure the complexion mod that owns those files is enabled when you rebuild.

**I can only select one perk / spell / weapon, picking a second unselects the first**
Fixed in 4.0.1. The multi-select lists needed Ctrl to add a second entry. Every list on the pages now toggles with a plain click; the full-catalogue deck still uses Ctrl+click, as its hint says.

**A mage follower fights with fists**
4.0.1 adds notes on the Combat and Gear pages: a combat style only decides what she reaches for. A mage needs a mage class, a combat style tagged prefers-magic (search "magic" in the combat style box, for example csMage*), and spells on the Gear page. A combat style on its own casts nothing. Also check that the spells you gave her are ones her class can cast.

**FollowerForge cannot find my Vortex setup / my game is on C:\games**
4.0.1 adds Settings → Vortex setup. Point it at your Vortex Skyrim SE folder (the one with profiles\ and mods\), and optionally your mod staging folder and the Skyrim SE folder holding SkyrimSE.exe and Data\. Empty boxes keep automatic detection. A failed discovery now opens this dialog with the saved values so you can correct them. Nothing in Vortex or Skyrim is modified.

**Rebuilding / reopening resets her appearance or settings**
Fixed in 4.0.1: a reopened follower keeps her hair colour, tints and complexion even when the face export is no longer in the scanned list or its name differs by RaceMenu's `_head` suffix, and Start from a kit no longer carries the previously opened follower's settings. The appearance-background colours and hair brightness themselves also changed in 4.0.1, so rebuild after updating.

**Hair behaves wildly (physics) with a Faster HDT-SMP head**
4.0.0 added the repair; it has not been confirmed in game yet. Rebuild her from Home and send me the build report lines starting `FACEGEN_SMP` — they say what the repair found and restored.

**Warpaint or overlays show as a black face / a rendered preview / other languages**
Tint-layer war paint now maps correctly in 4.0.1. RaceMenu overlay textures still do not transfer into a plugin (the build warns when a preset uses them). A rendered preview and translation remain on the list.
