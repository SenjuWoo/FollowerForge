using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using FollowerForge.BuildPipeline;
using FollowerForge.Domain;

namespace FollowerForge.Cli.Core;

/// <summary>
/// JSON Schemas generated from the compiled types with the serializer options each file is really
/// written with, so the schema can never disagree with what the code reads and writes.
/// </summary>
public static class Schemas
{
    public static readonly IReadOnlyList<string> Names = ["profile", "location-library", "manifest"];

    public static JsonNode Generate(string name)
    {
        var (type, options, title) = name.ToLowerInvariant() switch
        {
            "profile" => (typeof(FollowerProfile), ProfileIo.Options, "FollowerForge follower profile"),
            // locations.json and manifest.json are written with PascalCase names and enum names.
            "location-library" => (typeof(LocationLibrary), PascalWithEnumNames(), "FollowerForge spawn-location library"),
            "manifest" => (typeof(FollowerManifest), PascalWithEnumNames(), "FollowerForge build manifest"),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown schema."),
        };

        // A copy: ProfileIo.Options may already be locked by use, and the exporter needs a resolver.
        var copy = new JsonSerializerOptions(options) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
        var schema = copy.GetJsonSchemaAsNode(type, new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = (context, node) =>
            {
                // Computed helpers (IsUsable, IsEmpty) are written but never read back.
                if (context.PropertyInfo is { Set: null } && node is JsonObject obj) obj["readOnly"] = true;
                return node;
            },
        });
        if (schema is JsonObject root)
        {
            var ordered = new JsonObject
            {
                ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
                ["title"] = title,
            };
            foreach (var (key, value) in root.ToList())
            {
                root.Remove(key);
                ordered[key] = value;
            }
            return ordered;
        }
        return schema;
    }

    /// <summary>Short content hash of the profile schema: changes exactly when the profile shape changes.</summary>
    public static string ProfileSchemaVersion() => Hash(Generate("profile"));

    public static string Hash(JsonNode schema) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(schema.ToJsonString())))[..12].ToLowerInvariant();

    private static JsonSerializerOptions PascalWithEnumNames() => new() { Converters = { new JsonStringEnumConverter() } };
}
