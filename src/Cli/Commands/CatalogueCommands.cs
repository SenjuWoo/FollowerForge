using System.Text.Json;
using FollowerForge.AssetIndex;
using FollowerForge.BuildPipeline;
using FollowerForge.Cli.Core;
using FollowerForge.Domain;
using FollowerForge.SkyrimRecords;

namespace FollowerForge.Cli.Commands;

/// <summary>One catalogue record with every column (detail parsed, not as an escaped string).</summary>
public sealed record RecordData(
    string FormKey,
    IndexedRecordType Type,
    string? EditorId,
    string? DisplayName,
    string SourcePlugin,
    string WinningPlugin,
    IReadOnlyList<string> RequiredMasters,
    uint MajorFlags,
    string? SourceMod,
    JsonElement? Detail)
{
    public static RecordData From(IndexedRecord r)
    {
        JsonElement? detail = null;
        if (r.DetailJson is { Length: > 0 } text)
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                detail = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                detail = JsonSerializer.SerializeToElement(text);
            }
        }
        return new RecordData(r.FormKey, r.Type, r.EditorId, r.DisplayName, r.SourcePlugin, r.WinningPlugin,
            r.RequiredMasters, r.MajorFlags, r.SourceMod, detail);
    }
}

public sealed record IndexData(
    string Catalogue,
    bool UpToDate,
    bool Rebuilt,
    bool QuarantinedDamagedCache,
    long? Plugins,
    long? Records,
    long? Assets,
    double? ElapsedSeconds,
    IReadOnlyList<UnreadablePlugin> Unreadable);

/// <param name="Total">Matches before --limit; with <paramref name="TotalIsExact"/> false it is a lower bound.</param>
public sealed record SearchData(int Total, bool TotalIsExact, int Limit, IReadOnlyList<RecordData> Records);

public sealed record VoiceFilesData(string Folder, bool Present);
public sealed record InspectData(RecordData Record, VoiceFilesData? VoiceFiles);

public sealed record RacesData(int RaceRecords, int Total, bool CreaturesIncluded, int Limit, IReadOnlyList<RaceOption> Races);

public sealed record SpeakableVoice(string EditorId, string FormKey, string ModelId);

public sealed record VoicesData(
    string XvaSynthRoot,
    bool Installed,
    int Models,
    bool CanMakeFuz,
    int? VoiceTypes,
    int? Total,
    int Limit,
    IReadOnlyList<SpeakableVoice> Speakable);

public sealed record VoiceCoverageEntry(string VoiceFormKey, string? EditorId, int TotalLines, IReadOnlyList<VoiceContribution> Contributions);

public sealed record VoiceCoverageData(
    int PluginsScanned,
    DateTimeOffset BuiltUtc,
    int? ScannedNow,
    int Total,
    int Limit,
    IReadOnlyList<VoiceCoverageEntry> Voices);

public sealed record AssetData(string Path, bool Found, AssetFile? Asset, string? Where);

public sealed record HubsData(IReadOnlyList<AssetHub> Hubs, bool CatalogueUsed, string Note);

/// <summary>index, search, inspect, races, voices, voice-coverage, assets, hubs: facts from the catalogue.</summary>
public static class CatalogueCommands
{
    /// <summary>Upper bound for counting matches in JSON mode; above it `total` is a lower bound.</summary>
    private const int CountCap = 10000;

    public static int Index(CommandContext ctx)
    {
        var env = ctx.DiscoverEnvironment();
        var dbPath = ctx.DbPath;
        var o = ctx.Out;
        var quarantined = false;

        // A corrupt cache must not brick the very command that rebuilds it. The wizard already
        // quarantines and retries; the CLI used to throw SqliteException and leave the user stuck.
        try
        {
            if (ctx.Has("if-stale") && CatalogBuilder.IsFresh(env, dbPath))
            {
                o.WriteLine("Catalogue is up to date with the current deployment; nothing to do.");
                ctx.Data = new IndexData(dbPath, true, false, false, null, null, null, null, []);
                return ExitCodes.Ok;
            }
        }
        catch (Exception ex) when (CatalogDb.IsCacheFailure(ex))
        {
            o.WriteLine("Catalogue cache is damaged — rebuilding it from scratch.");
            CatalogDb.QuarantineBrokenCache(dbPath, ctx.Log);
            quarantined = true;
        }

        CatalogBuilder.CatalogSummary summary;
        try
        {
            summary = new CatalogBuilder(ctx.Log).Build(env, dbPath);
        }
        catch (Exception ex) when (CatalogDb.IsCacheFailure(ex))
        {
            o.WriteLine("Catalogue cache is damaged — rebuilding it from scratch.");
            CatalogDb.QuarantineBrokenCache(dbPath, ctx.Log);
            quarantined = true;
            summary = new CatalogBuilder(ctx.Log).Build(env, dbPath);
        }
        o.WriteLine($"Indexed {summary.Records} records and {summary.Assets} assets " +
                    $"from {summary.Plugins} plugins in {summary.Elapsed:mm\\:ss}.");
        o.WriteLine($"Catalogue: {dbPath}");
        foreach (var skipped in summary.Unreadable ?? [])
        {
            o.WriteLine($"WARNING: could not read {skipped.Plugin} - skipped ({skipped.Reason})");
            ctx.Findings.Add(new CliFinding("warning", "plugin-unreadable", $"Could not read {skipped.Plugin}: {skipped.Reason}", skipped.Plugin));
        }
        ctx.Data = new IndexData(dbPath, false, true, quarantined, summary.Plugins, summary.Records, summary.Assets,
            summary.Elapsed.TotalSeconds, summary.Unreadable ?? []);
        return ExitCodes.Ok;
    }

    public static int Search(CommandContext ctx)
    {
        IndexedRecordType? type = null;
        if (ctx.Get("type") is { } typeText)
        {
            if (!RecordTypes.TryParse(typeText, out var parsed))
            {
                var near = Suggest.Nearest(typeText, RecordTypes.Spellings());
                throw CliException.Usage("bad-type",
                    $"Unknown --type '{typeText}'." + (near is null ? "" : $" Did you mean '{near}'?"),
                    $"Valid: {string.Join(", ", Enum.GetNames<IndexedRecordType>())} (or signatures such as csty, npc_, vtyp).",
                    $"fforge search --type {near ?? "Race"} --text Nord");
            }
            type = parsed;
        }
        var limit = ctx.Int("limit", 50, 1);
        var text = ctx.Get("text");
        var plugin = ctx.Get("plugin");
        var editorId = ctx.Get("editor-id");
        var name = ctx.Get("name");

        using var db = ctx.OpenCatalogue();
        IReadOnlyList<IndexedRecord> results;
        int total;
        var exact = true;
        if (editorId is not null || name is not null)
        {
            // The catalogue matches LIKE %text% across several columns; narrow in memory.
            var raw = db.SearchRecords(type, editorId ?? name, CountCap, plugin);
            var filtered = raw
                .Where(r => editorId is null || string.Equals(r.EditorId, editorId, StringComparison.OrdinalIgnoreCase))
                .Where(r => name is null || (r.DisplayName?.Contains(name, StringComparison.OrdinalIgnoreCase) ?? false))
                .Where(r => text is null || Matches(r, text))
                .ToList();
            total = filtered.Count;
            exact = raw.Count < CountCap;
            results = filtered.Take(limit).ToList();
        }
        else
        {
            results = db.SearchRecords(type, text, limit, plugin);
            total = results.Count;
            if (ctx.Json && results.Count == limit)
            {
                // Only JSON reports a total; human output stays exactly as it was (and as fast).
                if (text is null && plugin is null) total = (int)db.CountRecords(type);
                else
                {
                    var counted = db.SearchRecords(type, text, CountCap, plugin).Count;
                    total = counted;
                    exact = counted < CountCap;
                }
            }
        }

        foreach (var r in results)
        {
            ctx.Out.WriteLine($"{r.Type,-12} {r.FormKey,-40} {r.EditorId ?? "-",-40} " +
                              $"{r.DisplayName ?? "-",-30} win={r.WinningPlugin}");
        }
        ctx.Out.WriteLine($"{results.Count} result(s).");
        ctx.Data = new SearchData(total, exact, limit, results.Select(RecordData.From).ToList());
        return ExitCodes.Ok;
    }

    private static bool Matches(IndexedRecord r, string text) =>
        (r.EditorId?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false)
        || (r.DisplayName?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false)
        || r.FormKey.Contains(text, StringComparison.OrdinalIgnoreCase)
        || r.WinningPlugin.Contains(text, StringComparison.OrdinalIgnoreCase);

    public static int Inspect(CommandContext ctx)
    {
        var fk = ctx.Get("formkey")!;
        if (!FormKeyText.TryParse(fk, out var id, out var plugin))
        {
            var looksLikeName = !fk.Contains(':');
            throw CliException.Usage("bad-formkey",
                $"'{fk}' is not a FormKey. Expected {FormKeyText.Shape}: six hex digits, a colon, the plugin file.",
                "Find the record and copy its FormKey from the search results.",
                looksLikeName ? $"fforge search --editor-id {Quote(fk)}" : $"fforge search --text {Quote(fk.Split(':')[0])}");
        }

        using var db = ctx.OpenCatalogue();
        var normalized = $"{id}:{plugin}";
        var rec = db.GetRecord(normalized)
                  ?? db.SearchRecords(null, id, 50, plugin)
                      .FirstOrDefault(r => r.FormKey.Equals(normalized, StringComparison.OrdinalIgnoreCase));
        if (rec is null)
            throw new CliException(ExitCodes.MissingPrerequisite, "record-not-found",
                $"No record {normalized} in the catalogue.",
                "Check the id and plugin, or search for the record. A plugin enabled after the last index needs 'fforge index'.",
                $"fforge search --text {id} --plugin {Quote(plugin)}");

        var o = ctx.Out;
        o.WriteLine($"{rec.Type} {rec.FormKey}");
        o.WriteLine($"  EditorID : {rec.EditorId}");
        o.WriteLine($"  Name     : {rec.DisplayName}");
        o.WriteLine($"  Source   : {rec.SourcePlugin}  (mod: {rec.SourceMod ?? "?"})");
        o.WriteLine($"  Winning  : {rec.WinningPlugin}");
        o.WriteLine($"  Masters  : {string.Join(", ", rec.RequiredMasters)}");
        if (rec.DetailJson is not null)
        {
            o.WriteLine("  Detail   :");
            using var doc = JsonDocument.Parse(rec.DetailJson);
            o.WriteLine("    " + JsonSerializer.Serialize(doc.RootElement,
                new JsonSerializerOptions { WriteIndented = true }).Replace("\n", "\n    "));
        }

        VoiceFilesData? voiceFiles = null;
        // Voice types: verify voice files on disk now that the asset index is available.
        if (rec.Type == IndexedRecordType.VoiceType && rec.EditorId is not null)
        {
            var voiceDir = $@"sound\voice\{rec.SourcePlugin}\{rec.EditorId}";
            var present = db.AssetPathPrefixExists(voiceDir);
            o.WriteLine($"  Voice files ({voiceDir}\\): {(present ? "PRESENT" : "not found")}");
            voiceFiles = new VoiceFilesData(voiceDir, present);
        }
        ctx.Data = new InspectData(RecordData.From(rec), voiceFiles);
        return ExitCodes.Ok;
    }

    public static int Races(CommandContext ctx)
    {
        var limit = ctx.Int("limit", 25, 1);
        using var db = ctx.OpenCatalogue();
        var all = db.SearchRecords(IndexedRecordType.Race, null, 20000);
        // --creatures shows what the combat-transformation picker offers, which is wider
        // than the identity picker on purpose: she cannot BE a dragon, but she can turn
        // into one, and the face belongs to her base race either way.
        var creatures = ctx.Has("creatures");
        var offered = RaceSuitability.Offer(all, includeCreatures: creatures);
        var scope = creatures ? "offered (creatures included)" : "usable";

        ctx.Out.WriteLine($"{all.Count} race records → {offered.Count} {scope}\n");
        foreach (var r in offered.Take(limit))
            ctx.Out.WriteLine($"  {r.Class,-15} {Text.Trim(r.Name, 34),-34} {r.Note}");
        ctx.Data = new RacesData(all.Count, offered.Count, creatures, limit, offered.Take(limit).ToList());
        return ExitCodes.Ok;
    }

    public static int Voices(CommandContext ctx)
    {
        var limit = ctx.Int("limit", 40, 1);
        var catalog = new VoiceModelCatalog(ctx.Get("xvasynth"));
        var o = ctx.Out;
        o.WriteLine();
        o.WriteLine($"xVASynth : {(catalog.Installed ? catalog.Root : "NOT FOUND — custom lines unavailable")}");
        o.WriteLine($"models   : {catalog.Models.Count}");
        o.WriteLine($"lip/fuz  : {(catalog.CanMakeFuz ? "ready (FaceFXWrapper + xWMAEncode + fuz_extractor)" : "MISSING — lines would be silent")}");
        ctx.Data = new VoicesData(catalog.Root, catalog.Installed, catalog.Models.Count, catalog.CanMakeFuz, null, null, limit, []);
        if (!catalog.Installed)
            return ctx.Fail(ExitCodes.Negative, "xvasynth-not-found",
                $"xVASynth is not installed at {catalog.Root}, so no voice can speak custom lines.",
                "Install xVASynth (free on Steam) or point at it with --xvasynth DIR. Followers still work with stock voice lines.",
                "fforge voices --xvasynth \"D:\\Games\\xVASynth\"");

        if (!File.Exists(ctx.DbPath))
        {
            o.WriteLine();
            throw ctx.MissingCatalogue(ctx.DbPath, "needed to cross-check your voice types");
        }

        using var db = new CatalogDb(ctx.DbPath, ctx.Log);
        var voices = db.SearchRecords(IndexedRecordType.VoiceType, ctx.Get("text"), 20000)
            .Where(v => !string.IsNullOrWhiteSpace(v.EditorId))
            .ToList();

        var speakable = voices.Where(v => catalog.CanSpeak(v.EditorId)).ToList();
        o.WriteLine($"\n{speakable.Count} of {voices.Count} voice types in your load order can speak custom lines:\n");
        var shown = speakable.OrderBy(v => v.EditorId, StringComparer.OrdinalIgnoreCase).Take(limit).ToList();
        foreach (var v in shown)
            o.WriteLine($"  {Text.Trim(v.EditorId!, 34),-34} model {catalog.ForVoiceType(v.EditorId)!.ModelId}");
        ctx.Data = new VoicesData(catalog.Root, true, catalog.Models.Count, catalog.CanMakeFuz, voices.Count, speakable.Count, limit,
            shown.Select(v => new SpeakableVoice(v.EditorId!, v.FormKey, catalog.ForVoiceType(v.EditorId)!.ModelId)).ToList());
        return ExitCodes.Ok;
    }

    /// <summary>
    /// Shows what dialogue a follower inherits for free from her voice type — RDO and anything
    /// else installed that keys lines to a voice rather than to a specific NPC.
    /// </summary>
    public static int VoiceCoverage(CommandContext ctx)
    {
        var limit = ctx.Int("limit", 25, 1);
        int? scanned = null;
        if (ctx.Has("scan"))
        {
            var env = ctx.DiscoverEnvironment();
            var built = new VoiceCoverageScanner(ctx.Log).Scan(env);
            VoiceCoverageScanner.Save(built);
            ctx.Out.WriteLine($"Scanned {built.PluginsScanned} plugins → {built.Voices.Count} voice types with extra dialogue.");
            scanned = built.PluginsScanned;
        }

        var library = VoiceCoverageScanner.Load()
                      ?? throw new CliException(ExitCodes.MissingPrerequisite, "voice-coverage-missing",
                          "No voice-coverage data yet.",
                          "Scan your load order once (a minute or two).",
                          "fforge voice-coverage --scan");

        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(ctx.DbPath))
        {
            using var db = new CatalogDb(ctx.DbPath, ctx.Log);
            foreach (var v in db.SearchRecords(IndexedRecordType.VoiceType, null, 20000))
                if (v.EditorId is { Length: > 0 }) names[v.FormKey] = v.EditorId;
        }

        var filter = ctx.Get("text");
        var o = ctx.Out;
        o.WriteLine($"\nScanned {library.PluginsScanned} plugins on {library.BuiltUtc:yyyy-MM-dd}.\n");
        var matching = library.Voices
            .Where(v => filter is null || names.GetValueOrDefault(v.VoiceFormKey, v.VoiceFormKey).Contains(filter, StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var voice in matching.Take(limit))
        {
            var name = names.GetValueOrDefault(voice.VoiceFormKey, voice.VoiceFormKey);
            o.WriteLine($"{name,-32} +{voice.TotalLines,5} lines from {voice.Contributions.Count} mod(s)");
            foreach (var c in voice.Contributions.Take(4))
                o.WriteLine($"{"",34}{c.Lines,5}  {c.Plugin}");
        }
        ctx.Data = new VoiceCoverageData(library.PluginsScanned, library.BuiltUtc, scanned, matching.Count, limit,
            matching.Take(limit).Select(v => new VoiceCoverageEntry(v.VoiceFormKey, names.GetValueOrDefault(v.VoiceFormKey),
                v.TotalLines, v.Contributions)).ToList());
        return ExitCodes.Ok;
    }

    /// <summary>assets --path textures\...\x.dds — is this file actually in the load order?</summary>
    public static int Assets(CommandContext ctx)
    {
        var rel = ctx.Get("path")!;
        using var db = ctx.OpenCatalogue();
        var asset = db.GetAsset(rel);
        if (asset is null)
        {
            ctx.Out.WriteLine($"NOT FOUND: {rel}");
            ctx.Data = new AssetData(rel, false, null, null);
            return ctx.Fail(ExitCodes.Negative, "asset-not-found", $"{rel} is not in the load order (loose or in an archive).",
                "Paths are Data-relative (textures\\..., meshes\\...). A mod installed after the last index needs 'fforge index'.",
                "fforge assets --path \"meshes\\actors\\character\\character assets\\skeleton.nif\"");
        }
        var where = asset.Container == AssetContainerKind.Loose
            ? $"loose file from \"{asset.SourceMod ?? "?"}\""
            : $"inside archive {asset.ContainerName}";
        ctx.Out.WriteLine($"FOUND: {asset.RelPath}\n  {where}");
        ctx.Data = new AssetData(rel, true, asset, where);
        return ExitCodes.Ok;
    }

    /// <summary>hubs — which free modder's resources are installed, and what they really cover.</summary>
    public static int Hubs(CommandContext ctx)
    {
        var db = ctx.TryOpenCatalogue();
        try
        {
            var hubs = HubCatalog.Detect(db);
            var o = ctx.Out;
            o.WriteLine();
            foreach (var hub in hubs)
            {
                o.WriteLine($"{(hub.Installed ? "[installed]" : "[missing]  ")} {hub.Name}  by {hub.Author}");
                o.WriteLine($"     covers     : {hub.Covering}");
                o.WriteLine($"     does NOT   : {hub.NotCovering}");
                if (hub.Installed && hub.SourceMod is not null)
                    o.WriteLine($"     from       : {hub.SourceMod}");
                o.WriteLine($"     {hub.Url}");
                o.WriteLine();
            }
            const string note = "Free hubs cover support maps and geometry only. Skin colour, hair and eye textures still come "
                                + "from your own mods, or from your own hub if you have permission to redistribute them.";
            o.WriteLine("Free hubs cover support maps and geometry only. Skin colour, hair and eye");
            o.WriteLine("textures still come from your own mods, or from your own hub if you have");
            o.WriteLine("permission to redistribute them.");
            ctx.Data = new HubsData(hubs, db is not null, note);
            return ExitCodes.Ok;
        }
        finally { db?.Dispose(); }
    }

    private static string Quote(string s) => s.Contains(' ') ? $"\"{s}\"" : s;
}
