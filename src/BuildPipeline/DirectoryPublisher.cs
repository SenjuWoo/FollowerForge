using Serilog;

namespace FollowerForge.BuildPipeline;

internal static class DirectoryPublisher
{
    // ponytail: rollback for IO failures, not crash-atomic or concurrent same-target builds.
    internal static void Publish(string staging, string finalDir, ILogger log)
    {
        var finalParent = Path.GetDirectoryName(finalDir)!;
        // Prepare on the destination volume before touching a previous successful build.
        Directory.CreateDirectory(finalParent);
        var incoming = Path.Combine(finalParent, ".ff-incoming-" + Guid.NewGuid().ToString("N"));
        var backup = Path.Combine(finalParent, ".ff-backup-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(incoming);
            foreach (var directory in Directory.EnumerateDirectories(staging, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(incoming, Path.GetRelativePath(staging, directory)));
            foreach (var file in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(incoming, Path.GetRelativePath(staging, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
            if (Directory.Exists(finalDir)) MoveDirectory(finalDir, backup, log);
            try { MoveDirectory(incoming, finalDir, log); }
            catch
            {
                if (Directory.Exists(backup)) MoveDirectory(backup, finalDir, log);
                throw;
            }
        }
        finally
        {
            if (Directory.Exists(incoming)) Directory.Delete(incoming, recursive: true);
        }
        // Publication succeeded. Cleanup failure must not misreport it as a failed build.
        foreach (var obsolete in new[] { backup, staging })
        {
            try { if (Directory.Exists(obsolete)) Directory.Delete(obsolete, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { log.Warning(ex, "Published successfully; could not remove {Directory}", obsolete); }
        }
    }

    /// <summary>
    /// Renames a folder, retrying briefly when Windows refuses. A folder whose files were written a
    /// moment ago is often still open in an antivirus or search-indexer scan, and renaming it then
    /// fails with "access denied" although nothing is wrong; this was the build failure that came
    /// and went between runs. A refusal that outlasts the retries is real and is thrown.
    /// </summary>
    internal static void MoveDirectory(string source, string destination, ILogger log)
    {
        const int attempts = 20;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(source, destination);
                if (attempt > 1) log.Information("Renamed {Source} on attempt {Attempt}", source, attempt);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       && attempt < attempts && Directory.Exists(source) && !Directory.Exists(destination))
            {
                Thread.Sleep(Math.Min(25 * attempt, 250));
            }
        }
    }
}
