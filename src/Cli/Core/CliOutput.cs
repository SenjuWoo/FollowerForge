using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using FollowerForge.Domain;

namespace FollowerForge.Cli.Core;

/// <summary>One finding in the envelope: severity is "info", "warning" or "error".</summary>
public sealed record CliFinding(string Severity, string Code, string Message, string? Subject = null)
{
    public static CliFinding From(ValidationFinding f) =>
        new(f.Severity switch
        {
            ValidationSeverity.Error => "error",
            ValidationSeverity.Warning => "warning",
            _ => "info",
        }, f.Code, f.Message, f.Subject);
}

/// <summary>The error block of a failed run.</summary>
public sealed record CliError(string Code, string Message, string? Hint, string? Example);

/// <summary>
/// The one JSON document every command prints with --json. `ok` is true exactly when `error` is
/// null (exit 0, or 3 for an environment found with warnings).
/// </summary>
public sealed record CliEnvelope(
    bool Ok,
    string Command,
    string Version,
    object? Data,
    IReadOnlyList<CliFinding> Findings,
    CliError? Error);

/// <summary>Serialisation and rendering shared by every command.</summary>
public static class CliOutput
{
    /// <summary>
    /// Envelope options: camelCase, enums as their names (the same names `search --type` accepts),
    /// nulls kept so every document has a stable shape, non-ASCII written as UTF-8.
    /// </summary>
    public static JsonSerializerOptions JsonOptions(bool pretty) => new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = null,
        WriteIndented = pretty,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        // Face morphs store FLT_MAX and the odd NaN; a report must never die on a float.
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        ReferenceHandler = ReferenceHandler.IgnoreCycles,
    };

    public static void WriteEnvelope(TextWriter writer, CliEnvelope envelope, bool pretty)
    {
        writer.Write(JsonSerializer.Serialize(envelope, JsonOptions(pretty)));
        writer.WriteLine();
        writer.Flush();
    }

    /// <summary>The human-mode rendering of an error: a rustc-style block on stderr.</summary>
    public static void WriteHumanError(TextWriter err, CliError error)
    {
        err.WriteLine($"error[{error.Code}]: {error.Message}");
        if (!string.IsNullOrWhiteSpace(error.Hint)) err.WriteLine($"  hint: {error.Hint}");
        if (!string.IsNullOrWhiteSpace(error.Example)) err.WriteLine($"  example: {error.Example}");
        err.Flush();
    }
}
