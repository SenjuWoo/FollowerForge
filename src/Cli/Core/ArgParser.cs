namespace FollowerForge.Cli.Core;

/// <summary>Options and positionals of one invocation, already checked against the command's spec.</summary>
public sealed class ParsedArgs
{
    private readonly Dictionary<string, List<string>> _values = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Positionals { get; } = [];

    public bool Has(string name) => _values.ContainsKey(name);

    /// <summary>The last value given (a repeated non-repeatable option keeps the last, as before).</summary>
    public string? Get(string name) => _values.TryGetValue(name, out var v) && v.Count > 0 ? v[^1] : null;

    public IReadOnlyList<string> All(string name) =>
        _values.TryGetValue(name, out var v) ? v.Where(x => x.Length > 0).ToList() : [];

    internal void Add(string name, string value)
    {
        if (!_values.TryGetValue(name, out var list)) _values[name] = list = [];
        list.Add(value);
    }

    public IEnumerable<string> Names => _values.Keys;
}

/// <summary>
/// Table-driven option parsing. Arity comes from the spec, so a switch such as `--zip` can never
/// swallow the token after it, and every rejection names the nearest valid spelling.
/// </summary>
public static class ArgParser
{
    /// <summary>Options every command accepts.</summary>
    public static readonly IReadOnlyList<OptionSpec> Global =
    [
        OptionSpec.Flag("json", "Print exactly one JSON document (the envelope) on stdout."),
        OptionSpec.Flag("pretty", "Indent the JSON output."),
        OptionSpec.Flag("help", "Show this command's usage and exit 0."),
    ];

    public static ParsedArgs Parse(IReadOnlyList<string> tokens, CommandSpec spec)
    {
        var parsed = new ParsedArgs();
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token is "-h" or "-?")
            {
                parsed.Add("help", "");
                continue;
            }
            if (!token.StartsWith("--", StringComparison.Ordinal) || token.Length == 2)
            {
                parsed.Positionals.Add(token);
                continue;
            }

            var name = token[2..];
            string? inline = null;
            var eq = name.IndexOf('=');
            if (eq > 0)
            {
                inline = name[(eq + 1)..];
                name = name[..eq];
            }

            // A command's own declaration wins over the global one: `env --json FILE` keeps its
            // optional value while `--json` stays a plain switch everywhere else.
            var option = spec.Option(name) ?? Global.FirstOrDefault(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (option is null) throw UnknownOption(name, spec);

            switch (option.Arity)
            {
                case OptionArity.Flag:
                    parsed.Add(option.Name, inline ?? "");
                    break;
                case OptionArity.OptionalValue:
                    if (inline is not null) parsed.Add(option.Name, inline);
                    else if (i + 1 < tokens.Count && !IsOptionToken(tokens[i + 1])) parsed.Add(option.Name, tokens[++i]);
                    else parsed.Add(option.Name, "");
                    break;
                default:
                    if (inline is not null) parsed.Add(option.Name, inline);
                    else if (i + 1 < tokens.Count && !IsOptionToken(tokens[i + 1])) parsed.Add(option.Name, tokens[++i]);
                    else
                        throw CliException.Usage("missing-value",
                            $"--{option.Name} needs a value ({option.Value}).",
                            option.Description,
                            Example(spec, option));
                    break;
            }
        }

        if (parsed.Has("help")) return parsed; // --help wins over everything else

        CheckPositionals(parsed, spec);
        foreach (var option in spec.Options.Where(o => o.Required))
        {
            if (parsed.Get(option.Name) is { Length: > 0 }) continue;
            throw CliException.Usage("missing-option",
                $"{spec.Name} needs --{option.Name} {option.Value}.",
                option.Description,
                spec.Examples.FirstOrDefault(e => e.Contains("--" + option.Name, StringComparison.OrdinalIgnoreCase))
                ?? Example(spec, option));
        }
        return parsed;
    }

    /// <summary>A token that starts another option. A single dash ("-5", "-") is a value.</summary>
    private static bool IsOptionToken(string token) =>
        token.StartsWith("--", StringComparison.Ordinal) && token.Length > 2;

    private static void CheckPositionals(ParsedArgs parsed, CommandSpec spec)
    {
        if (spec.Positionals.Count == 0)
        {
            if (parsed.Positionals.Count == 0) return;
            var stray = parsed.Positionals[0];
            var asOption = spec.Options.FirstOrDefault(o => o.Name.Equals(stray.TrimStart('-'), StringComparison.OrdinalIgnoreCase));
            throw CliException.Usage("unexpected-argument",
                $"{spec.Name} does not take '{stray}' here.",
                asOption is not null
                    ? $"Options start with two dashes: --{asOption.Name}."
                    : "Every value belongs to an option (--name value). A switch such as --zip takes no value.",
                spec.Examples.FirstOrDefault());
        }

        for (var i = 0; i < spec.Positionals.Count; i++)
        {
            var p = spec.Positionals[i];
            if (i >= parsed.Positionals.Count)
            {
                if (p.Required)
                    throw CliException.Usage("missing-argument", $"{spec.Name} needs <{p.Name}>.", p.Description, spec.Examples.FirstOrDefault());
                continue;
            }
            var value = parsed.Positionals[i];
            if (p.Allowed.Count > 0 && !p.Allowed.Contains(value, StringComparer.OrdinalIgnoreCase))
            {
                var near = Suggest.Nearest(value, p.Allowed);
                throw CliException.Usage("bad-argument",
                    $"'{value}' is not a valid <{p.Name}>." + (near is null ? "" : $" Did you mean '{near}'?"),
                    $"Valid: {string.Join(", ", p.Allowed)}.",
                    $"fforge {spec.Name} {near ?? p.Allowed[0]}");
            }
        }
        // `help character new` passes several words; only commands that declare a trailing
        // positional accept extras, and they read Positionals themselves.
        if (parsed.Positionals.Count > spec.Positionals.Count && spec.Positionals[^1].Allowed.Count > 0)
            throw CliException.Usage("unexpected-argument",
                $"{spec.Name} does not take '{parsed.Positionals[spec.Positionals.Count]}'.",
                null, spec.Examples.FirstOrDefault());
    }

    private static CliException UnknownOption(string name, CommandSpec spec)
    {
        var names = spec.Options.Select(o => o.Name).Concat(Global.Select(g => g.Name)).ToList();
        var near = Suggest.Nearest(name, names);
        var hint = near is not null
            ? $"Did you mean --{near}? {spec.Option(near)?.Description ?? ""}".TrimEnd()
            : $"{spec.Name} accepts: {string.Join(" ", spec.Options.Select(o => "--" + o.Name))}.";
        return CliException.Usage("unknown-option",
            $"{spec.Name} has no option --{name}.",
            hint,
            near is not null && spec.Option(near) is { } o ? Example(spec, o) : spec.Examples.FirstOrDefault());
    }

    /// <summary>The first documented example that uses the option, else a minimal synthetic call.</summary>
    private static string Example(CommandSpec spec, OptionSpec option)
    {
        var documented = spec.Examples.FirstOrDefault(e => e.Contains("--" + option.Name + " ", StringComparison.OrdinalIgnoreCase)
                                                           || e.EndsWith("--" + option.Name, StringComparison.OrdinalIgnoreCase));
        if (documented is not null) return documented;
        var parts = new List<string> { "fforge", spec.Name };
        foreach (var required in spec.Options.Where(o => o.Required && o.Name != option.Name))
            parts.Add($"--{required.Name} {required.Value}");
        parts.Add(option.Value is null ? "--" + option.Name : $"--{option.Name} {option.Value}");
        return string.Join(' ', parts);
    }
}
