using System.Text.Json;
using FollowerForge.AssetIndex;
using FollowerForge.BuildPipeline;
using FollowerForge.Cli.Core;
using FollowerForge.Domain;
using FollowerForge.ModManagers;

namespace FollowerForge.Cli.Commands;

public sealed record SampleData(string Path);

public sealed record NewCharacterData(
    string Path,
    string Name,
    string PluginName,
    CharacterArchetype Archetype,
    bool Female,
    int Lines,
    IReadOnlyList<string> Next);

public sealed record ValidateData(
    string File,
    bool Valid,
    bool CatalogueUsed,
    bool LocationLibraryUsed,
    bool VoiceSynthesisChecked,
    IReadOnlyList<ProfileIssue> Failures,
    IReadOnlyList<ProfileIssue> Warnings,
    IReadOnlyList<ResolvedReference> ResolvedReferences);

/// <summary>sample-profile, character new, character validate: starting and checking a profile.</summary>
public static class AuthoringCommands
{
    public static int SampleProfile(CommandContext ctx)
    {
        var path = ctx.Get("out") ?? "follower-profile.sample.json";
        ProfileIo.Save(path, CharacterTemplates.Sample());
        ctx.Out.WriteLine($"Sample profile written: {path}");
        ctx.Out.WriteLine("Edit it, then: FollowerForge.Cli.exe build --profile " + path);
        ctx.Data = new SampleData(Path.GetFullPath(path));
        return ExitCodes.Ok;
    }

    public static int New(CommandContext ctx)
    {
        var name = ctx.Get("name")!.Trim();
        if (!CharacterTemplates.TryParseArchetype(ctx.Get("archetype"), out var archetype))
        {
            var names = Enum.GetNames<CharacterArchetype>().Select(n => n.ToLowerInvariant()).ToList();
            var near = Suggest.Nearest(ctx.Get("archetype")!, names);
            throw CliException.Usage("bad-archetype",
                $"Unknown --archetype '{ctx.Get("archetype")}'." + (near is null ? "" : $" Did you mean '{near}'?"),
                $"Valid: {string.Join(", ", names)}.",
                $"fforge character new --name \"{name}\" --archetype {near ?? "warrior"}");
        }
        if (ctx.Has("female") && ctx.Has("male"))
            throw CliException.Usage("conflicting-options", "--female and --male cannot both be given.", "Female is the default.",
                $"fforge character new --name \"{name}\" --male");
        var female = !ctx.Has("male");

        var slug = new string(name.Where(char.IsAsciiLetterOrDigit).ToArray()).ToLowerInvariant();
        var path = ctx.Get("out") ?? $"{(slug.Length == 0 ? "follower" : slug)}.json";
        if (File.Exists(path) && !ctx.Has("force"))
            throw CliException.Usage("file-exists", $"{Path.GetFullPath(path)} already exists.",
                "Pick another --out, or add --force to overwrite it.",
                $"fforge character new --name \"{name}\" --out {Path.GetFileNameWithoutExtension(path)}-2.json");

        // Voice the starter lines only where synthesis works here (the same test the build uses),
        // so the file builds on every machine; on a machine without xVASynth they are subtitles.
        var voices = new VoiceModelCatalog(ctx.Get("xvasynth"));
        var synthesize = voices.Installed && voices.CanMakeFuz && File.Exists(voices.ServerExe)
                         && voices.CanSpeak(CharacterTemplates.VoiceEditorId(female));
        var profile = CharacterTemplates.New(name, archetype, female, synthesize);
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (dir is not null) Directory.CreateDirectory(dir);
        ProfileIo.Save(path, profile);

        var quoted = path.Contains(' ') ? $"\"{path}\"" : path;
        string[] next =
        [
            $"fforge character validate --file {quoted}",
            $"fforge build --profile {quoted} --zip",
        ];
        ctx.Out.WriteLine($"Profile written: {path}");
        ctx.Out.WriteLine($"  {name}, {archetype.ToString().ToLowerInvariant()}, {(female ? "female" : "male")}, plugin {profile.PluginName}, "
                          + $"{profile.Dialogue.Lines.Count} starter lines ({(synthesize ? "voiced with xVASynth" : "subtitles only: xVASynth not available")})");
        ctx.Out.WriteLine("Edit it (story, lines, gear, home), then:");
        foreach (var n in next) ctx.Out.WriteLine("  " + n);
        ctx.Data = new NewCharacterData(Path.GetFullPath(path), name, profile.PluginName, archetype, female,
            profile.Dialogue.Lines.Count, next);
        return ExitCodes.Ok;
    }

    public static int Validate(CommandContext ctx)
    {
        var file = ctx.RequireFile("file", "fforge character validate --file aria.json");
        var json = File.ReadAllText(file);

        var catalog = ctx.TryOpenCatalogue();
        try
        {
            LocationLibrary? library = null;
            var libraryPath = ctx.Get("library") ?? LocationLibraryBuilder.DefaultPath;
            try
            {
                library = LocationLibraryBuilder.Load(libraryPath);
            }
            catch (JsonException)
            {
                ctx.Findings.Add(new CliFinding("warning", "location-library-unreadable",
                    $"The location library at {libraryPath} cannot be read; run 'fforge locations --scan'."));
            }
            var voices = new VoiceModelCatalog(ctx.Get("xvasynth"));

            var report = new ProfileLinter(catalog, library, voices).Lint(json);
            if (report.NeedsCatalogue)
                throw ctx.MissingCatalogue(ctx.DbPath, "the profile uses edid: references");

            var o = ctx.Out;
            o.WriteLine($"Profile : {file}");
            foreach (var f in report.Failures)
            {
                o.WriteLine($"  FAIL {f.Code} at {Pointer(f.Path)}: {f.Message}");
                o.WriteLine($"       fix: {f.Fix}");
                ctx.Findings.Add(new CliFinding("error", f.Code, f.Message, f.Path));
            }
            foreach (var w in report.Warnings)
            {
                o.WriteLine($"  warn {w.Code} at {Pointer(w.Path)}: {w.Message}");
                o.WriteLine($"       fix: {w.Fix}");
                ctx.Findings.Add(new CliFinding("warning", w.Code, w.Message, w.Path));
            }
            foreach (var r in report.Resolved)
                o.WriteLine($"  resolved {r.Reference} -> {r.FormKey} ({r.Type}) at {r.Pointer}");
            o.WriteLine(report.Valid
                ? $"PROFILE OK ({report.Warnings.Count} warning(s))"
                : $"PROFILE INVALID ({report.Failures.Count} failure(s), {report.Warnings.Count} warning(s))");

            ctx.Data = new ValidateData(Path.GetFullPath(file), report.Valid, catalog is not null, library is not null,
                voices.Installed, report.Failures, report.Warnings, report.Resolved);
            if (report.Valid) return ExitCodes.Ok;
            var first = report.Failures[0];
            return ctx.Fail(ExitCodes.GateFailed, "validation-failed",
                $"{report.Failures.Count} problem(s); first at {Pointer(first.Path)}: {first.Message}", first.Fix,
                $"fforge character validate --file {(file.Contains(' ') ? $"\"{file}\"" : file)} --json");
        }
        finally { catalog?.Dispose(); }
    }

    private static string Pointer(string p) => p.Length == 0 ? "/" : p;
}
