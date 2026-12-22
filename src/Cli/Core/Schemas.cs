using System.Reflection;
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
/// written with, so the schema can never disagree with what the code reads and writes. The
/// descriptions are the types' own doc comments (<see cref="DomainDocs"/>).
/// </summary>
public static class Schemas
{
    public static readonly IReadOnlyList<string> Names = ["profile", "location-library", "manifest"];

    public static JsonNode Generate(string name, bool describe = true)
    {
        var (type, options, title) = name.ToLowerInvariant() switch
        {
            "profile" => (typeof(FollowerProfile), ProfileIo.Options, "FollowerForge follower profile"),
            // locations.json and manifest.json are written with PascalCase names and enum names.
            "location-library" => (typeof(LocationLibrary), PascalWithEnumNames(), "FollowerForge spawn-location library"),
            "manifest" => (typeof(FollowerManifest), PascalWithEnumNames(), "FollowerForge build manifest"),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown schema."),
        };

        // A type used in several places (RecordRef, LineContext) is described at the first one only.
        var described = new HashSet<MemberInfo>();
        // A copy: ProfileIo.Options may already be locked by use, and the exporter needs a resolver.
        var copy = new JsonSerializerOptions(options) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
        var schema = copy.GetJsonSchemaAsNode(type, new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = (context, node) =>
            {
                // Computed helpers (IsUsable, IsEmpty) are written but never read back.
                if (context.PropertyInfo is { Set: null } && node is JsonObject obj) obj["readOnly"] = true;
                if (describe) Describe(context, node, described);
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

    private static void Describe(JsonSchemaExporterContext context, JsonNode node, HashSet<MemberInfo> described)
    {
        if (node is not JsonObject obj || context.PropertyInfo is not { Set: not null } property) return;
        if (property.AttributeProvider is not MemberInfo member || !described.Add(member)) return;
        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        var parts = new[]
        {
            DomainDocs.ForProperty(member),
            type.IsEnum ? DomainDocs.ForEnum(type) : null,
        };
        var text = string.Join(" ", parts.Where(p => p is not null));
        if (text.Length > 0) obj["description"] = text;
    }

    /// <summary>
    /// Short content hash of a schema without its descriptions: changes exactly when the shape
    /// changes, not when a comment is reworded.
    /// </summary>
    public static string Version(string name) => Hash(Generate(name, describe: false));

    private static string Hash(JsonNode schema) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(schema.ToJsonString())))[..12].ToLowerInvariant();

    private static JsonSerializerOptions PascalWithEnumNames() => new() { Converters = { new JsonStringEnumConverter() } };
}
