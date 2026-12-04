using System.Text;
using FollowerForge.Cli.Core;

namespace FollowerForge.Cli;

/// <summary>
/// fforge — the FollowerForge command line. Exposes the same engine the UI uses, so every build is
/// reproducible and scriptable. Commands live in Commands/, the command table in Core/CommandTable.cs.
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        // JSON mode writes UTF-8 bytes whatever the console code page is: a redirected stdout would
        // otherwise use the OEM code page and mangle every non-ASCII name in the document.
        var json = args.Any(a => a.Equals("--json", StringComparison.OrdinalIgnoreCase)
                                 || a.StartsWith("--json=", StringComparison.OrdinalIgnoreCase));
        var stdout = json
            ? new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = false }
            : Console.Out;
        try
        {
            return CliHost.Run(args, stdout, Console.Error, processEntry: true);
        }
        finally
        {
            stdout.Flush();
            if (Environment.GetEnvironmentVariable("FFORGE_TRACE_ASSEMBLIES") == "1")
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName().Name).Order())
                    Console.Error.WriteLine("loaded: " + a);
        }
    }

    /// <summary>
    /// The whole CLI in-process, with injected streams: what Main does, minus the process-wide
    /// logger. Tests and embedding hosts call this.
    /// </summary>
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr) =>
        CliHost.Run(args, stdout, stderr, processEntry: false);
}
