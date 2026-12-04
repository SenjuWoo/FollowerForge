namespace FollowerForge.Cli.Core;

/// <summary>
/// An expected failure with everything needed to teach the right call: a stable code, what was
/// wrong, a one-line fix and a working example. Thrown anywhere in a command; the host renders it
/// as an envelope error (JSON) or a short block on stderr (human) and exits with <see cref="ExitCode"/>.
/// </summary>
public sealed class CliException(
    int exitCode,
    string code,
    string message,
    string? hint = null,
    string? example = null,
    object? data = null) : Exception(message)
{
    public int ExitCode { get; } = exitCode;
    public string Code { get; } = code;
    public string? Hint { get; } = hint;
    public string? Example { get; } = example;

    /// <summary>Partial result to keep in the envelope's data even though the command failed.</summary>
    public object? Payload { get; } = data;

    public static CliException Usage(string code, string message, string? hint = null, string? example = null) =>
        new(ExitCodes.Usage, code, message, hint, example);
}
