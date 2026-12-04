using System.Text;
using System.Text.Json;
using FollowerForge.BuildPipeline;
using FollowerForge.Cli.Core;

namespace FollowerForge.Cli.Commands;

public sealed record LinesExportData(
    string File,
    string List,
    string? Out,
    string Format,
    IReadOnlyList<string> Columns,
    int Count,
    IReadOnlyList<IReadOnlyDictionary<string, string>> Rows);

public sealed record LinesImportData(
    string File,
    string From,
    string Out,
    string List,
    bool Appended,
    int Imported,
    int Total,
    IReadOnlyList<string> IgnoredColumns,
    string? Backup);

/// <summary>lines export / lines import: dialogue as a flat table for spreadsheets and bulk authoring.</summary>
public static class LinesCommands
{
    public static int Export(CommandContext ctx)
    {
        var file = ctx.RequireFile("file", "fforge lines export --file aria.json --out aria-lines.csv");
        var profile = Profiles.Load(ctx, file);
        var list = ListPointer(ctx);
        var output = ctx.Get("out");
        var format = Format(ctx, output);

        var rows = DialogueTable.Export(profile, list, out var columns);
        var text = format == "json" ? DialogueTable.ToJson(rows) : DialogueTable.ToCsv(columns, rows);
        if (output is not null)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(output));
            if (dir is not null) Directory.CreateDirectory(dir);
            // A BOM makes spreadsheet programs read the CSV as UTF-8 instead of the ANSI code page.
            File.WriteAllText(output, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: format == "csv"));
            ctx.Out.WriteLine($"{rows.Count} line(s) written to {output} ({columns.Count} columns: {string.Join(", ", columns.Select(c => c.Name))}).");
        }
        else if (!ctx.Json)
        {
            // The table itself is the output; nothing else goes to stdout.
            ctx.StdOut.Write(text);
        }
        ctx.Data = new LinesExportData(Path.GetFullPath(file), list, output is null ? null : Path.GetFullPath(output), format,
            columns.Select(c => c.Name).ToList(), rows.Count, rows);
        return ExitCodes.Ok;
    }

    public static int Import(CommandContext ctx)
    {
        var file = ctx.RequireFile("file", "fforge lines import --file aria.json --from aria-lines.csv");
        var from = ctx.RequireFile("from", "fforge lines import --file aria.json --from aria-lines.csv");
        var profile = Profiles.Load(ctx, file);
        var list = ListPointer(ctx);
        var format = Format(ctx, from);
        var output = ctx.Get("out") ?? file;

        IReadOnlyList<IReadOnlyDictionary<string, string?>> rows;
        try
        {
            var text = File.ReadAllText(from);
            rows = format == "json" ? DialogueTable.FromJson(text) : DialogueTable.FromCsv(text);
        }
        catch (JsonException ex)
        {
            throw CliException.Usage("table-invalid", $"{from} is not a JSON array of line objects: {ex.Message.Split(" Path:")[0]}",
                "Export one to see the shape: fforge lines export --file <profile> --format json", null);
        }

        // An empty table almost always means a wrong file, a lost header or a failed export; taking
        // it at its word would wipe every line.
        if (rows.Count == 0 && !ctx.Has("allow-empty"))
            throw CliException.Usage("table-empty",
                $"{from} has no rows below the header, so importing it would {(ctx.Has("append") ? "add nothing" : "remove every line")}. Nothing was written.",
                "Check the file (one row per line, under a header row). To clear the lines on purpose, add --allow-empty.",
                $"fforge lines import --file {Quote(file)} --from {Quote(from)} --allow-empty");

        var problems = new List<DialogueTableProblem>();
        var ignored = new List<string>();
        var updated = DialogueTable.Import(profile, list, rows, ctx.Has("append"), problems, ignored);
        foreach (var column in ignored)
            ctx.Findings.Add(new CliFinding("warning", "column-ignored", $"Column '{column}' is not a field of a line; ignored.", column));
        if (updated is null)
        {
            foreach (var p in problems)
            {
                ctx.Err.WriteLine($"row {p.Row}, {p.Column}: {p.Message}" + (p.Fix is null ? "" : $" {p.Fix}"));
                ctx.Findings.Add(new CliFinding("error", p.Code, p.Fix is null ? p.Message : $"{p.Message} {p.Fix}", $"row {p.Row}/{p.Column}"));
            }
            var first = problems[0];
            throw new CliException(ExitCodes.GateFailed, "rows-invalid",
                $"{problems.Count} problem(s) in {from}; first at row {first.Row}, column {first.Column}: {first.Message}",
                (first.Fix is null ? "" : first.Fix + " ")
                + "Nothing was written. Fix those cells and import again (rows are numbered from 1 below the header).",
                null, new { problems });
        }

        // Overwriting the profile in place keeps the previous version beside it, so a wrong table
        // costs one rename instead of the lines.
        string? backup = null;
        if (Path.GetFullPath(output).Equals(Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase))
        {
            backup = file + ".bak";
            File.Copy(file, backup, overwrite: true);
        }
        ProfileIo.Save(output, updated);
        var total = DialogueTable.Export(updated, list, out _).Count;
        foreach (var column in ignored) ctx.Err.WriteLine($"warning: column '{column}' is not a field of a line; ignored.");
        ctx.Out.WriteLine($"Imported {rows.Count} line(s) from {from} into {output} ({total} line(s) in {list}).");
        if (backup is not null) ctx.Out.WriteLine($"Previous version: {backup}");
        ctx.Data = new LinesImportData(Path.GetFullPath(file), Path.GetFullPath(from), Path.GetFullPath(output), list,
            ctx.Has("append"), rows.Count, total, ignored, backup is null ? null : Path.GetFullPath(backup));
        return ExitCodes.Ok;
    }

    private static string Quote(string s) => s.Contains(' ') ? $"\"{s}\"" : s;

    private static string ListPointer(CommandContext ctx)
    {
        var list = ctx.Get("list") ?? DialogueTable.DefaultList;
        if (!list.StartsWith('/')) list = "/" + list.Replace('.', '/');
        try
        {
            DialogueTable.LineType(list);
        }
        catch (ArgumentException ex)
        {
            throw CliException.Usage("bad-list", ex.Message, $"The default is {DialogueTable.DefaultList}.",
                $"fforge {ctx.Spec.Name} --file aria.json --list {DialogueTable.DefaultList}");
        }
        return list;
    }

    private static string Format(CommandContext ctx, string? path)
    {
        var format = ctx.Get("format")?.ToLowerInvariant()
                     ?? (path is not null && path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? "json" : "csv");
        if (format is "csv" or "json") return format;
        throw CliException.Usage("bad-format", $"--format must be csv or json, not '{format}'.", null,
            $"fforge {ctx.Spec.Name} --file aria.json --format csv");
    }
}
