# Reply drafts for the mod page comments (4.0.2)

## "Is there a limit to the total number of interior records... 193 places out of 555 plugins"

Not a cap — that was a bug in how FollowerForge read Mod Organizer 2 profiles, and it's fixed in 4.0.2. FollowerForge was opening your plugins from a link folder that contained only the plugin files, without the game's string tables, so every localized cell and map-marker name came back empty. Base-game interiors and map markers were dropped silently, and only mod-placed spots (whose names came from the catalogue or their EditorIDs) survived — which is why the list favoured mods, had no vanilla interiors, and showed 0 places with just Skyrim and the DLCs. 4.0.2 opens each plugin from its real mod folder or game Data, where the strings live; a vanilla-only MO2 profile now finds 1,080 places (644 interior, 436 map markers) instead of 0. The same fix restores real names in the catalogue and pickers (they were falling back to EditorIDs). After updating, click Rescan on the Place page, or run `fforge index` once if you use the command line. Please tell me your count after rescanning — if anything is still missing, post the last few lines of `%LOCALAPPDATA%\FollowerForge\logs\ui-*.log` around "Location scan".

## Other 4.0.1 replies

The 4.0.1 reply drafts in `docs/nexus/NEXUS-REPLIES-4.0.1.md` still apply to 4.0.1's fixes
(skin colour, dark hair, High Poly Head complexion, multi-select pickers, mage combat style,
Vortex setup, rebuild reset, SMP hair, overlays).
