namespace FollowerForge.Cli.Core;

/// <summary>One documented process exit code.</summary>
public sealed record ExitCodeInfo(int Code, string Name, string Meaning);

/// <summary>
/// The CLI's exit codes, in one place. `capabilities`, `help` and docs/CLI.md all read this list,
/// so a script and an AI agent see the same contract the code returns.
/// </summary>
public static class ExitCodes
{
    public const int Ok = 0;
    public const int Negative = 1;
    public const int Usage = 2;
    public const int Warnings = 3;
    public const int MissingPrerequisite = 4;
    public const int BuildFailed = 5;
    public const int GateFailed = 6;
    public const int Internal = 70;

    public static readonly IReadOnlyList<ExitCodeInfo> All =
    [
        new(Ok, "ok", "Success."),
        new(Negative, "negative", "Negative result: not found, or nothing usable."),
        new(Usage, "usage", "Usage error: unknown command or option, missing or malformed value, unreadable input file."),
        new(Warnings, "warnings", "Environment discovered, with warnings."),
        new(MissingPrerequisite, "missing-prerequisite",
            "Missing prerequisite: no catalogue, no location library, no game setup. The error hint names the command that creates it."),
        new(BuildFailed, "build-failed", "Build failed; nothing was published."),
        new(GateFailed, "gate-failed", "Validation or determinism gate failed."),
        new(Internal, "internal", "Unexpected internal error. The message names the log file that holds the stack trace."),
    ];

    /// <summary>A run counts as successful for the JSON envelope's "ok" when it exits 0 or 3.</summary>
    public static bool IsSuccess(int code) => code is Ok or Warnings;

    public static string Describe(int code) =>
        All.FirstOrDefault(e => e.Code == code)?.Meaning ?? "Undocumented exit code.";
}
