namespace FollowerForge.Cli.Core;

/// <summary>How an option consumes the token after it.</summary>
public enum OptionArity
{
    /// <summary>A switch: never takes the next token.</summary>
    Flag,
    /// <summary>Always takes the next token as its value.</summary>
    Value,
    /// <summary>Takes the next token only when it is not itself an option (legacy `env --json FILE`).</summary>
    OptionalValue,
}

/// <summary>One option of one command.</summary>
/// <param name="Name">Without the leading dashes.</param>
/// <param name="Value">Placeholder shown in help (FILE, DIR, N); null for a flag.</param>
public sealed record OptionSpec(
    string Name,
    string? Value,
    string Description,
    bool Required = false,
    bool Repeatable = false,
    OptionArity Arity = OptionArity.Value)
{
    public static OptionSpec Flag(string name, string description) =>
        new(name, null, description, Arity: OptionArity.Flag);
}

/// <summary>A positional argument (`schema profile`).</summary>
public sealed record PositionalSpec(string Name, string Description, IReadOnlyList<string> Allowed, bool Required = false);

/// <summary>
/// One command as data. The table of these drives dispatch, parsing, `help`, `--help`, the
/// unknown-command and bad-option errors, `capabilities` and docs/CLI.md, so none of them can
/// drift from what the command accepts.
/// </summary>
public sealed record CommandSpec
{
    /// <summary>"build", or "character new" for a subcommand.</summary>
    public required string Name { get; init; }
    public required string Area { get; init; }
    public required string Summary { get; init; }
    public string? Details { get; init; }
    public IReadOnlyList<OptionSpec> Options { get; init; } = [];
    public IReadOnlyList<PositionalSpec> Positionals { get; init; } = [];
    public IReadOnlyList<string> Examples { get; init; } = [];

    /// <summary>The codes this command can return, beyond the global usage (2) and internal (70).</summary>
    public IReadOnlyList<ExitCodeInfo> ExitCodes { get; init; } = [];

    /// <summary>True when the command needs a game install to do its work.</summary>
    public bool NeedsGame { get; init; }

    /// <summary>Hidden from help listings (still dispatchable).</summary>
    public bool Hidden { get; init; }

    public required Func<CommandContext, int> Handler { get; init; }

    public OptionSpec? Option(string name) =>
        Options.FirstOrDefault(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}
