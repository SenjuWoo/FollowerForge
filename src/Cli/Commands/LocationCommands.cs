using System.Text.Json;
using FollowerForge.BuildPipeline;
using FollowerForge.Cli.Core;
using FollowerForge.Domain;

namespace FollowerForge.Cli.Commands;

public sealed record LocationScanData(int ScannedPlugins, int Locations);

/// <param name="Total">Places matching --text before --limit.</param>
public sealed record LocationsData(
    string Library,
    string GeneratedAtUtc,
    int ScannedPlugins,
    int LibrarySize,
    int Total,
    int Limit,
    LocationScanData? Scan,
    IReadOnlyList<SpawnLocation> Locations);

/// <summary>locations: rebuild or browse the spawn-location library.</summary>
public static class LocationCommands
{
    /// <summary>
    /// locations --scan            rebuild the library from the installed mods
    /// locations [--text QUERY]    browse it by name / area / source mod
    /// </summary>
    public static int Locations(CommandContext ctx)
    {
        var libPath = ctx.Get("file") ?? LocationLibraryBuilder.DefaultPath;
        var limit = ctx.Int("limit", 40, 1);
        var o = ctx.Out;

        LocationScanData? scan = null;
        if (ctx.Has("scan"))
        {
            var env = ctx.DiscoverEnvironment();
            var built = new LocationLibraryBuilder(ctx.Log).Build(env, libPath, ctx.Get("db"));
            o.WriteLine($"Scanned {built.ScannedPlugins} plugins → {built.Locations.Count} spawn locations.");
            o.WriteLine($"Library: {libPath}");
            scan = new LocationScanData(built.ScannedPlugins, built.Locations.Count);
        }

        LocationLibrary? library;
        try
        {
            library = LocationLibraryBuilder.Load(libPath);
        }
        catch (JsonException ex)
        {
            throw new CliException(ExitCodes.MissingPrerequisite, "location-library-unreadable",
                $"The location library at {libPath} cannot be read ({ex.Message.Split(" Path:")[0]}). It was probably written by another version.",
                "Rebuild it from your load order.", "fforge locations --scan");
        }
        if (library is null)
        {
            ctx.Err.WriteLine($"No location library at {libPath} — run 'FollowerForge.Cli.exe locations --scan' first.");
            ctx.Data = null;
            return ctx.Fail(ExitCodes.MissingPrerequisite, "location-library-missing", $"No location library at {libPath}.",
                "Build it from your load order (a minute or two).", "fforge locations --scan");
        }

        var text = ctx.Get("text");
        LocationCategory? category = null;
        if (ctx.Get("category") is { } wanted)
        {
            if (!Enum.TryParse<LocationCategory>(wanted, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
                throw CliException.Usage("bad-category",
                    $"'{wanted}' is not a place category. Categories: {string.Join(", ", Enum.GetNames<LocationCategory>())}.",
                    "Pick one of the listed categories.", "fforge locations --category Farm --json");
            category = parsed;
        }
        var hostile = ctx.Has("hostile");
        var results = LocationLibraryBuilder.Search(library, text, limit, category, hostile);
        var total = ctx.Json && results.Count == limit
            ? LocationLibraryBuilder.Search(library, text, int.MaxValue, category, hostile).Count
            : results.Count;
        o.WriteLine();
        o.WriteLine($"{"PLACE",-46} {"CATEGORY",-11} {"KIND",-9} {"USED BY",-8} REQUIRES");
        foreach (var loc in results)
            o.WriteLine($"{Text.Trim(loc.Display, 46),-46} {loc.Category,-11} {loc.Kind,-9} {loc.Popularity,-8} {loc.RequiredPlugin}");
        o.WriteLine($"\n{results.Count} of {library.Locations.Count} places.");
        ctx.Data = new LocationsData(libPath, library.GeneratedAtUtc, library.ScannedPlugins, library.Locations.Count,
            total, limit, scan, results);
        return ExitCodes.Ok;
    }
}
