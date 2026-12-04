using FollowerForge.BuildPipeline;
using Serilog;
using Serilog.Core;

namespace FollowerForge.Cli.Core;

/// <summary>
/// Resolves the command, parses its options, runs it and renders the outcome: the JSON envelope
/// in JSON mode, the command's own text plus a taught error block in human mode.
///
/// Nothing heavy happens before the handler runs: help, usage errors, `capabilities` and `schema`
/// load no game libraries, open no database and create no log file.
/// </summary>
public static class CliHost
{
    /// <summary>What the leading tokens named.</summary>
    internal sealed record Resolution(CommandSpec? Spec, List<string> Rest, string? Group = null);

    private sealed class RunState
    {
        public string Command = "";
        public Logger? Logger;
        public CommandContext? Context;
        public CliError? Error;
        public object? Data;
    }

    /// <param name="processEntry">
    /// True only from Main: the logger becomes the process-wide Serilog logger (engine code that logs
    /// through the static Log keeps working) and the system console sink is used in human mode.
    /// In-process callers (tests) leave global state alone.
    /// </param>
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, bool processEntry = false)
    {
        var json = args.Any(a => a.Equals("--json", StringComparison.OrdinalIgnoreCase)
                                 || a.StartsWith("--json=", StringComparison.OrdinalIgnoreCase));
        var pretty = args.Any(a => a.Equals("--pretty", StringComparison.OrdinalIgnoreCase));
        var state = new RunState();
        int exit;

        try
        {
            exit = Execute(args, stdout, stderr, json, pretty, processEntry, state);
            state.Error ??= state.Context?.Failure;
        }
        catch (CliException ex)
        {
            exit = ex.ExitCode;
            state.Error = new CliError(ex.Code, ex.Message, ex.Hint, ex.Example);
            state.Data = ex.Payload ?? state.Context?.Data ?? state.Data;
            if (!json) CliOutput.WriteHumanError(stderr, state.Error);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            exit = ExitCodes.Internal;
            // The stack trace goes to the log file only; the console gets one line and the path.
            try
            {
                state.Logger ??= CliLogging.Create(null, false);
                state.Logger.ForContext(CliLogging.FileOnlyProperty, true)
                    .Error(ex, "fforge {Command} failed", state.Command);
            }
            catch (Exception)
            {
                // Logging must never mask the original failure.
            }
            state.Error = new CliError("internal", $"{ex.GetType().Name}: {ex.Message}",
                $"Unexpected failure; the stack trace is in {CliLogging.CurrentLogFile}.", null);
            state.Data = state.Context?.Data;
            if (!json) CliOutput.WriteHumanError(stderr, state.Error);
        }

        // A non-success exit always explains itself in JSON, even when the command only printed
        // its human verdict ("BUILD FAILED") and returned the code. Human mode already said it.
        if (!ExitCodes.IsSuccess(exit) && state.Error is null)
            state.Error = new CliError(ExitCodes.All.FirstOrDefault(e => e.Code == exit)?.Name ?? "failed",
                ExitCodes.Describe(exit), null, null);
        if (json)
        {
            var envelope = new CliEnvelope(state.Error is null,
                state.Command.Length == 0 ? HelpText.Program : state.Command,
                AppVersion.Current, state.Data, state.Context?.Findings ?? [], state.Error);
            CliOutput.WriteEnvelope(stdout, envelope, pretty);
        }
        stdout.Flush();

        if (state.Logger is not null)
        {
            if (processEntry) Log.CloseAndFlush();
            else state.Logger.Dispose();
        }
        return exit;
    }

    private static int Execute(string[] args, TextWriter stdout, TextWriter stderr, bool json, bool pretty,
        bool processEntry, RunState state)
    {
        var resolution = Resolve(args);
        if (resolution.Group is { } group)
        {
            // `fforge character --help`
            state.Command = group;
            var subs = CommandTable.All.Where(c => c.Name.StartsWith(group + " ", StringComparison.OrdinalIgnoreCase)).ToList();
            state.Data = subs.Select(HelpText.Doc).ToList();
            if (!json)
            {
                stdout.WriteLine($"{HelpText.Program} {group} <subcommand> [options]");
                stdout.WriteLine();
                foreach (var s in subs) stdout.WriteLine($"  {s.Name,-20} {s.Summary}");
                stdout.WriteLine();
                stdout.WriteLine($"Details: {HelpText.Program} {subs[0].Name} --help");
            }
            return ExitCodes.Ok;
        }

        var spec = resolution.Spec;
        if (spec is null)
        {
            if (args.Contains("--version"))
            {
                state.Data = new { version = AppVersion.Current };
                if (!json) stdout.WriteLine(AppVersion.Current);
                return ExitCodes.Ok;
            }
            var asked = args.Any(IsHelpToken);
            state.Data = CommandTable.All.Where(c => !c.Hidden).Select(HelpText.Doc).ToList();
            if (!json) HelpText.WriteGeneral(stdout);
            if (asked) return ExitCodes.Ok;
            // Bare `fforge` prints the usage and exits 2, as it always did.
            state.Error = new CliError("missing-command", "No command given.",
                "Pick one of the commands listed by 'fforge help'.", "fforge doctor");
            return ExitCodes.Usage;
        }

        state.Command = spec.Name;
        if (resolution.Rest.Any(IsHelpToken))
        {
            state.Data = HelpText.Doc(spec);
            if (!json) HelpText.WriteCommand(stdout, spec);
            return ExitCodes.Ok;
        }

        var parsed = ArgParser.Parse(resolution.Rest, spec);
        state.Context = new CommandContext(spec, parsed, json, pretty, stdout, stderr, () =>
            state.Logger ??= CliLogging.Create(json ? null : stdout,
                useSystemConsole: processEntry && ReferenceEquals(stdout, Console.Out)));
        // Engine code that logs through the static logger must land in the same sinks. Creating the
        // logger is free; the log file only opens on the first event.
        if (processEntry) Log.Logger = state.Context.Log;
        var exit = spec.Handler(state.Context);
        state.Data = state.Context.Data;
        return exit;
    }

    private static bool IsHelpToken(string a) => a is "--help" or "-h" or "-?";

    /// <summary>
    /// The command named by the leading tokens ("build", "character new") and the tokens after it.
    /// Unknown names throw a usage error that names the nearest valid command.
    /// </summary>
    internal static Resolution Resolve(IReadOnlyList<string> args)
    {
        if (args.Count == 0) return new Resolution(null, []);
        var first = args[0];
        if (first.StartsWith('-'))
        {
            if (first is "--help" or "-h" or "-?" or "--version" or "--json" or "--pretty")
                return new Resolution(null, []);
            throw CliException.Usage("unknown-option", $"'{first}' is not a command.",
                "Commands come first: fforge <command> [options].", "fforge help");
        }

        if (CommandTable.Groups.Contains(first, StringComparer.OrdinalIgnoreCase))
        {
            var group = first.ToLowerInvariant();
            var subs = CommandTable.All.Where(c => c.Name.StartsWith(group + " ", StringComparison.Ordinal)).ToList();
            var subNames = subs.Select(s => s.Name[(group.Length + 1)..]).ToList();
            var second = args.Count > 1 ? args[1] : null;
            if (second is null || second.StartsWith('-'))
            {
                if (args.Skip(1).Any(IsHelpToken)) return new Resolution(null, [], group);
                throw CliException.Usage("missing-subcommand",
                    $"'{group}' needs a subcommand: {string.Join(", ", subNames)}.",
                    string.Join("  ", subs.Select(s => $"{s.Name}: {s.Summary}")),
                    subs[0].Examples.FirstOrDefault());
            }
            var match = subs.FirstOrDefault(s => s.Name.Equals($"{group} {second}", StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                var near = Suggest.Nearest(second, subNames);
                throw CliException.Usage("unknown-command",
                    $"'{group} {second}' is not a command." + (near is null ? "" : $" Did you mean '{group} {near}'?"),
                    $"{group} subcommands: {string.Join(", ", subNames)}.",
                    near is null ? subs[0].Examples.FirstOrDefault() : $"fforge {group} {near} --help");
            }
            return new Resolution(match, args.Skip(2).ToList());
        }

        var spec = CommandTable.All.FirstOrDefault(c => c.Name.Equals(first, StringComparison.OrdinalIgnoreCase));
        if (spec is not null) return new Resolution(spec, args.Skip(1).ToList());

        var near2 = Suggest.Nearest(first, CommandTable.All.Select(c => c.Name.Split(' ')[0]).Distinct());
        throw CliException.Usage("unknown-command",
            $"Unknown command '{first}'." + (near2 is null ? "" : $" Did you mean '{near2}'?"),
            "Run 'fforge help' for the list of commands.",
            near2 is null ? "fforge help" : $"fforge {near2} --help");
    }
}
