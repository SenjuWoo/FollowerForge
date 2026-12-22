using System.Text.Json;
using System.Text.Json.Nodes;
using FollowerForge.BuildPipeline;
using FollowerForge.Cli.Core;

namespace FollowerForge.Cli.Commands;

public sealed record EnvelopeDoc(IReadOnlyList<string> Fields, string Ok, string Findings, string Error);

/// <summary>One command in the short listing; `help NAME --json` has its options, examples and exit codes.</summary>
public sealed record CommandSummary(string Name, string Summary, string Usage);

/// <param name="Commands"><see cref="CommandSummary"/> by default, <see cref="CommandDoc"/> with --full.</param>
public sealed record CapabilitiesData(
    string Program,
    string Executable,
    string Version,
    EnvelopeDoc Envelope,
    IReadOnlyList<ExitCodeInfo> ExitCodes,
    IReadOnlyList<OptionDoc> GlobalOptions,
    IReadOnlyList<object> Commands,
    string CommandDetails,
    IReadOnlyList<RecordTypeInfo> RecordTypes,
    string ProfileSchemaVersion,
    IReadOnlyList<string> Schemas,
    string ReferenceShorthand);

public sealed record SchemaData(string Name, string Version, JsonNode Schema);

/// <summary>help, capabilities, schema: the CLI describing itself. None of them touches the game or the disk.</summary>
public static class MetaCommands
{
    public static int Help(CommandContext ctx)
    {
        if (ctx.Has("markdown"))
        {
            var md = HelpText.Markdown();
            ctx.Out.Write(md);
            ctx.Data = new { markdown = md };
            return ExitCodes.Ok;
        }
        var words = ctx.Args.Positionals;
        if (words.Count == 0)
        {
            HelpText.WriteGeneral(ctx.Out);
            ctx.Data = CommandTable.All.Where(c => !c.Hidden).Select(HelpText.Doc).ToList();
            return ExitCodes.Ok;
        }

        var name = string.Join(' ', words).ToLowerInvariant();
        var spec = CommandTable.All.FirstOrDefault(c => c.Name == name);
        if (spec is null && CommandTable.Groups.Contains(name))
        {
            var subs = CommandTable.All.Where(c => c.Name.StartsWith(name + " ", StringComparison.Ordinal)).ToList();
            foreach (var s in subs) HelpText.WriteCommand(ctx.Out, s);
            ctx.Data = subs.Select(HelpText.Doc).ToList();
            return ExitCodes.Ok;
        }
        if (spec is null)
        {
            var near = Suggest.Nearest(name, CommandTable.All.Select(c => c.Name));
            throw CliException.Usage("unknown-command",
                $"No command '{name}'." + (near is null ? "" : $" Did you mean '{near}'?"),
                "Run 'fforge help' for the list of commands.",
                near is null ? "fforge help" : $"fforge help {near}");
        }
        HelpText.WriteCommand(ctx.Out, spec);
        ctx.Data = HelpText.Doc(spec);
        return ExitCodes.Ok;
    }

    private const string GameOptions = " [--game-path DIR] [--mo2-instance DIR] [--mo2-profile NAME]";

    public static int Capabilities(CommandContext ctx)
    {
        var commands = CommandTable.All.Where(c => !c.Hidden).ToList();
        var data = new CapabilitiesData(
            HelpText.Program,
            "FollowerForge.Cli.exe",
            AppVersion.Current,
            new EnvelopeDoc(["ok", "command", "version", "data", "findings", "error"],
                "true exactly when error is null (exit 0, or 3 = environment found with warnings)",
                "[{severity: info|warning|error, code, message, subject?}]",
                "null | {code, message, hint, example}"),
            Core.ExitCodes.All,
            ArgParser.Global.Select(o => new OptionDoc(o.Name, o.Value, "none", false, false, o.Description)).ToList(),
            ctx.Has("full")
                ? commands.Select(HelpText.Doc).ToList<object>()
                : commands.Select(c => new CommandSummary(c.Name, c.Summary, HelpText.Usage(c)[(HelpText.Program.Length + 1)..].Replace(GameOptions, " [GAME]", StringComparison.Ordinal))).ToList<object>(),
            "[GAME] = [--game-path DIR] [--mo2-instance DIR] [--mo2-profile NAME], only needed when discovery fails. "
            + "fforge help NAME --json: one command's options, examples and exit codes. fforge capabilities --full --json: all of them.",
            RecordTypes.All(),
            Schemas.Version("profile"),
            Schemas.Names,
            "In a profile, any {\"FormKey\": ...} may be \"edid:EditorID\" or \"edid:EditorID@Plugin.esp\"; "
            + "build, batch and character validate resolve it through the catalogue.");

        if (!ctx.Json)
        {
            var o = ctx.Out;
            o.WriteLine($"FollowerForge {data.Version} ({data.Program} = {data.Executable})");
            o.WriteLine($"Commands ({data.Commands.Count}): {string.Join(", ", commands.Select(c => c.Name))}");
            o.WriteLine($"Record types: {string.Join(", ", data.RecordTypes.Select(t => t.Name))}");
            o.WriteLine($"Profile schema version: {data.ProfileSchemaVersion}  (fforge schema profile)");
            o.WriteLine($"Exit codes: {string.Join(", ", data.ExitCodes.Select(e => $"{e.Code} {e.Name}"))}");
            o.WriteLine("Full machine-readable contract: fforge capabilities --full --json");
        }
        ctx.Data = data;
        return Core.ExitCodes.Ok;
    }

    public static int Schema(CommandContext ctx)
    {
        var name = ctx.Args.Positionals.FirstOrDefault()?.ToLowerInvariant() ?? "profile";
        var schema = Schemas.Generate(name);
        if (!ctx.Json)
            ctx.StdOut.WriteLine(schema.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }));
        ctx.Data = new SchemaData(name, Schemas.Version(name), schema);
        return Core.ExitCodes.Ok;
    }
}
