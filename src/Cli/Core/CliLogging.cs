using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace FollowerForge.Cli.Core;

/// <summary>
/// The CLI logger. Creating it costs nothing: the file (and the log directory) is only opened on
/// the first event, so `--help`, `capabilities`, `schema` and usage errors never touch the disk.
///
/// Human mode shows log lines on stderr, so stdout carries only the command's result and can be
/// piped or parsed. JSON mode writes the log file only, so stdout carries exactly one JSON document
/// and stderr stays empty.
/// </summary>
public static class CliLogging
{
    public const string OutputTemplate = "[{Level:u3}] {Message:lj}{NewLine}{Exception}";

    /// <summary>Events tagged with this property go to the file only (stack traces of internal errors).</summary>
    public const string FileOnlyProperty = "FileOnly";

    public static string LogDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FollowerForge", "logs");

    /// <summary>Today's file of the daily rolling log (Serilog appends the date to "fforge-.log").</summary>
    public static string CurrentLogFile => Path.Combine(LogDirectory, $"fforge-{DateTime.Now:yyyyMMdd}.log");

    /// <param name="humanOut">Where human-mode log lines go (stderr); null in JSON mode.</param>
    /// <param name="useSystemConsole">True when <paramref name="humanOut"/> is the process's stderr (keeps colours).</param>
    public static Logger Create(TextWriter? humanOut, bool useSystemConsole) =>
        new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Sink(new LazySink(humanOut, useSystemConsole))
            .CreateLogger();

    /// <summary>Builds the real sinks on the first event and forwards every event to them.</summary>
    private sealed class LazySink(TextWriter? humanOut, bool useSystemConsole) : ILogEventSink, IDisposable
    {
        private readonly object _gate = new();
        private Logger? _inner;

        public void Emit(LogEvent logEvent)
        {
            Logger inner;
            lock (_gate) inner = _inner ??= Build();
            inner.Write(logEvent);
        }

        private Logger Build()
        {
            var config = new LoggerConfiguration().MinimumLevel.Verbose();
            try
            {
                Directory.CreateDirectory(LogDirectory);
                config.WriteTo.File(Path.Combine(LogDirectory, "fforge-.log"), rollingInterval: RollingInterval.Day);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // No writable log folder must not stop a build; the console still shows the lines.
            }
            if (humanOut is not null)
            {
                config.WriteTo.Logger(lc =>
                {
                    lc.Filter.ByExcluding(e => e.Properties.ContainsKey(FileOnlyProperty));
                    if (useSystemConsole)
                        lc.WriteTo.Console(outputTemplate: OutputTemplate, standardErrorFromLevel: LogEventLevel.Verbose);
                    else lc.WriteTo.Sink(new WriterSink(humanOut));
                });
            }
            return config.CreateLogger();
        }

        public void Dispose()
        {
            lock (_gate) _inner?.Dispose();
        }
    }

    /// <summary>Plain-text sink over an injected writer, so in-process tests see the same lines.</summary>
    private sealed class WriterSink(TextWriter writer) : ILogEventSink
    {
        private readonly MessageTemplateTextFormatter _formatter = new(OutputTemplate);

        public void Emit(LogEvent logEvent)
        {
            lock (writer) _formatter.Format(logEvent, writer);
        }
    }
}
