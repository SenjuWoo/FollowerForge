using System.Text;

namespace FollowerForge.Cli.Core;

/// <summary>An option as `capabilities` and `help --json` describe it.</summary>
public sealed record OptionDoc(string Name, string? Value, string Takes, bool Required, bool Repeatable, string Description);

public sealed record PositionalDoc(string Name, bool Required, IReadOnlyList<string> Allowed, string Description);

/// <summary>A command as `capabilities` and `help --json` describe it.</summary>
public sealed record CommandDoc(
    string Name,
    string Area,
    string Summary,
    string? Details,
    string Usage,
    bool NeedsGame,
    IReadOnlyList<OptionDoc> Options,
    IReadOnlyList<PositionalDoc> Positionals,
    IReadOnlyList<string> Examples,
    IReadOnlyList<ExitCodeInfo> ExitCodes);

/// <summary>Human help, JSON help and docs/CLI.md, all rendered from the command table.</summary>
public static class HelpText
{
    public const string Program = "fforge";

    public static string Usage(CommandSpec spec)
    {
        var parts = new List<string> { Program, spec.Name };
        foreach (var p in spec.Positionals)
            parts.Add(p.Required ? $"<{p.Name}>" : $"[{p.Name}]");
        foreach (var o in spec.Options)
        {
            var text = o.Arity switch
            {
                OptionArity.Flag => $"--{o.Name}",
                OptionArity.OptionalValue => $"--{o.Name} [{o.Value}]",
                _ => $"--{o.Name} {o.Value}",
            };
            if (o.Repeatable) text += " ...";
            parts.Add(o.Required ? text : $"[{text}]");
        }
        return string.Join(' ', parts);
    }

    public static CommandDoc Doc(CommandSpec spec) => new(
        spec.Name, spec.Area, spec.Summary, spec.Details, Usage(spec), spec.NeedsGame,
        spec.Options.Select(o => new OptionDoc(o.Name, o.Value,
            o.Arity switch { OptionArity.Flag => "none", OptionArity.OptionalValue => "optional", _ => "required" },
            o.Required, o.Repeatable, o.Description)).ToList(),
        spec.Positionals.Select(p => new PositionalDoc(p.Name, p.Required, p.Allowed, p.Description)).ToList(),
        spec.Examples,
        ExitCodesOf(spec));

    /// <summary>The command's own codes plus the two every command can return.</summary>
    public static IReadOnlyList<ExitCodeInfo> ExitCodesOf(CommandSpec spec)
    {
        var codes = new List<ExitCodeInfo>(spec.ExitCodes);
        if (codes.All(c => c.Code != ExitCodes.Usage))
            codes.Add(ExitCodes.All.First(e => e.Code == ExitCodes.Usage));
        codes.Add(ExitCodes.All.First(e => e.Code == ExitCodes.Internal));
        return codes.OrderBy(c => c.Code).ToList();
    }

    public static void WriteGeneral(TextWriter w)
    {
        w.WriteLine($"FollowerForge command line ({Program} = FollowerForge.Cli.exe)");
        w.WriteLine();
        w.WriteLine($"Usage: {Program} <command> [options]      {Program} help <command>      {Program} <command> --help");
        foreach (var area in CommandTable.All.Where(c => !c.Hidden).GroupBy(c => c.Area))
        {
            w.WriteLine();
            w.WriteLine(area.Key + ":");
            foreach (var c in area)
                w.WriteLine($"  {c.Name,-20} {c.Summary}");
        }
        w.WriteLine();
        w.WriteLine("Every command takes --json (one JSON document on stdout) and --pretty (indented JSON).");
        w.WriteLine("Commands that read the game also take --game-path, --mo2-instance and --mo2-profile.");
        w.WriteLine($"Machine-readable contract: {Program} capabilities --full --json     Profile schema: {Program} schema profile");
        w.WriteLine($"Exit codes: {string.Join(", ", ExitCodes.All.Select(e => $"{e.Code} {e.Name}"))}.");
    }

    public static void WriteCommand(TextWriter w, CommandSpec spec)
    {
        w.WriteLine($"{Program} {spec.Name} - {spec.Summary}");
        if (spec.Details is not null)
        {
            w.WriteLine();
            w.WriteLine(spec.Details);
        }
        w.WriteLine();
        w.WriteLine("Usage: " + Usage(spec));
        if (spec.Positionals.Count > 0)
        {
            w.WriteLine();
            w.WriteLine("Arguments:");
            foreach (var p in spec.Positionals)
                w.WriteLine($"  {p.Name,-24} {p.Description}" + (p.Allowed.Count > 0 ? $" ({string.Join(" | ", p.Allowed)})" : ""));
        }
        if (spec.Options.Count > 0)
        {
            w.WriteLine();
            w.WriteLine("Options:");
            foreach (var o in spec.Options)
            {
                var left = o.Value is null ? $"--{o.Name}" : $"--{o.Name} {o.Value}";
                var flags = (o.Required ? "required. " : "") + (o.Repeatable ? "repeatable. " : "");
                w.WriteLine($"  {left,-24} {flags}{o.Description}");
            }
        }
        w.WriteLine($"  {"--json / --pretty",-24} JSON envelope on stdout / indented.");
        if (spec.Examples.Count > 0)
        {
            w.WriteLine();
            w.WriteLine("Examples:");
            foreach (var e in spec.Examples) w.WriteLine("  " + e);
        }
        w.WriteLine();
        w.WriteLine("Exit codes:");
        foreach (var e in ExitCodesOf(spec)) w.WriteLine($"  {e.Code,-3} {e.Meaning}");
    }

    /// <summary>The reference half of docs/CLI.md, generated so the doc lists exactly what the table holds.</summary>
    public static string Markdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine("## Command reference");
        sb.AppendLine();
        sb.AppendLine($"Generated from the command table (`{Program} help --markdown`). `{Program}` is `FollowerForge.Cli.exe`.");
        foreach (var area in CommandTable.All.Where(c => !c.Hidden).GroupBy(c => c.Area))
        {
            sb.AppendLine();
            sb.AppendLine($"### {area.Key}");
            foreach (var c in area)
            {
                sb.AppendLine();
                sb.AppendLine($"#### `{c.Name}`");
                sb.AppendLine();
                sb.AppendLine(c.Summary + (c.NeedsGame ? " Reads the game setup." : ""));
                if (c.Details is not null)
                {
                    sb.AppendLine();
                    sb.AppendLine(c.Details);
                }
                sb.AppendLine();
                sb.AppendLine("```");
                sb.AppendLine(Usage(c));
                sb.AppendLine("```");
                if (c.Options.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("| Option | Value | Notes |");
                    sb.AppendLine("|---|---|---|");
                    foreach (var o in c.Options)
                    {
                        var notes = (o.Required ? "**required.** " : "") + (o.Repeatable ? "repeatable. " : "") + o.Description;
                        sb.AppendLine($"| `--{o.Name}` | {o.Value ?? ""} | {notes.Replace("|", "\\|")} |");
                    }
                }
                if (c.Examples.Count > 0)
                {
                    sb.AppendLine();
                    foreach (var e in c.Examples) sb.AppendLine($"- `{e}`");
                }
                sb.AppendLine();
                sb.AppendLine("Exit codes: " + string.Join(", ", ExitCodesOf(c).Select(e => $"{e.Code} ({e.Name})")) + ".");
            }
        }
        return sb.ToString();
    }
}
