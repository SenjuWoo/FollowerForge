using System.Collections;
using System.Reflection;
using System.Text.Json.Serialization;
using FollowerForge.Domain;

namespace FollowerForge.BuildPipeline;

/// <summary>One serialised member of a profile type, with the name it has in profile JSON.</summary>
public sealed record ProfileMember(PropertyInfo Property, string JsonName);

/// <summary>A value found while walking a profile instance.</summary>
/// <param name="Pointer">JSON pointer into the profile file ("/Behavior/OtherRelationships/0/Npc").</param>
/// <param name="Path">The same location with list indices folded ("Behavior.OtherRelationships[].Npc").</param>
public sealed record ProfileNode(string Pointer, string Path, object Value, ProfileMember? Member);

/// <summary>
/// Reflection over the profile types, so every tool that inspects a profile (reference
/// resolution, validation, the dialogue table) follows the types as they are compiled today. A
/// field another package adds tomorrow is walked without anyone editing a list.
///
/// Members are what <see cref="ProfileIo"/> round-trips: public, readable, settable (init counts)
/// and not [JsonIgnore]. Computed read-only helpers such as IsUsable are skipped.
/// </summary>
public static class ProfileWalker
{
    private static readonly Dictionary<Type, IReadOnlyList<ProfileMember>> Cache = [];

    public static IReadOnlyList<ProfileMember> Members(Type type)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(type, out var cached)) return cached;
            var members = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanRead && p.SetMethod is { IsPublic: true } && p.GetIndexParameters().Length == 0)
                .Where(p => p.GetCustomAttribute<JsonIgnoreAttribute>() is not { Condition: JsonIgnoreCondition.Always })
                // Declaration order, which is also the order the serializer writes.
                .OrderBy(p => p.MetadataToken)
                .Select(p => new ProfileMember(p, p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? p.Name))
                .ToList();
            Cache[type] = members;
            return members;
        }
    }

    /// <summary>True for the composite types worth descending into: the Domain's own classes and records.</summary>
    public static bool IsComposite(Type type) =>
        type.IsClass
        && type != typeof(string)
        && type != typeof(RecordRef)
        && type.Assembly == typeof(FollowerProfile).Assembly;

    /// <summary>The element type of a list-like member, or null. Strings are not lists.</summary>
    public static Type? ElementType(Type type)
    {
        if (type == typeof(string)) return null;
        if (type.IsArray) return type.GetElementType();
        var enumerable = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
            ? type
            : type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        return enumerable?.GetGenericArguments()[0];
    }

    /// <summary>The value type of a string-keyed dictionary member, or null.</summary>
    public static Type? DictionaryValueType(Type type)
    {
        var element = ElementType(type);
        return element is { IsGenericType: true } kv
               && kv.GetGenericTypeDefinition() == typeof(KeyValuePair<,>)
               && kv.GetGenericArguments()[0] == typeof(string)
            ? kv.GetGenericArguments()[1]
            : null;
    }

    public static string EscapePointer(string token) => token.Replace("~", "~0").Replace("/", "~1");

    /// <summary>
    /// Every non-null value in the profile, depth first, with its pointer and folded path.
    /// Lists contribute one node per element; dictionaries one per value.
    /// </summary>
    public static IEnumerable<ProfileNode> Walk(object root)
    {
        var stack = new Stack<(object Value, string Pointer, string Path, ProfileMember? Member)>();
        stack.Push((root, "", "", null));
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        while (stack.Count > 0)
        {
            var (value, pointer, path, member) = stack.Pop();
            yield return new ProfileNode(pointer, path, value, member);
            var type = value.GetType();
            if (!IsComposite(type) || !visited.Add(value)) continue;

            var children = new List<(object, string, string, ProfileMember?)>();
            foreach (var m in Members(type))
            {
                var child = m.Property.GetValue(value);
                if (child is null) continue;
                var childPointer = pointer + "/" + EscapePointer(m.JsonName);
                var childPath = path.Length == 0 ? m.JsonName : path + "." + m.JsonName;
                if (child is string || child is not IEnumerable list)
                {
                    children.Add((child, childPointer, childPath, m));
                    continue;
                }
                if (DictionaryValueType(child.GetType()) is not null)
                {
                    foreach (var entry in list)
                    {
                        var kvType = entry!.GetType();
                        var key = (string)kvType.GetProperty("Key")!.GetValue(entry)!;
                        var item = kvType.GetProperty("Value")!.GetValue(entry);
                        if (item is not null)
                            children.Add((item, childPointer + "/" + EscapePointer(key), childPath + "[]", m));
                    }
                    continue;
                }
                var index = 0;
                foreach (var item in list)
                {
                    if (item is not null) children.Add((item, childPointer + "/" + index, childPath + "[]", m));
                    index++;
                }
            }
            // Reverse so the stack yields in declaration order.
            for (var i = children.Count - 1; i >= 0; i--) stack.Push(children[i]);
        }
    }

    /// <summary>
    /// Every folded path in <paramref name="rootType"/> where a value of <paramref name="target"/>
    /// (or a list of them) can sit. Walks types, not instances, so empty lists count too. Recursive
    /// types (a dialogue tree) are followed once.
    /// </summary>
    public static IReadOnlyList<string> PathsOfType(Type rootType, Type target)
    {
        var found = new List<string>();
        Visit(rootType, "", []);
        return found;

        void Visit(Type type, string path, HashSet<Type> onPath)
        {
            if (!onPath.Add(type)) return;
            foreach (var m in Members(type))
            {
                var memberType = Nullable.GetUnderlyingType(m.Property.PropertyType) ?? m.Property.PropertyType;
                var memberPath = path.Length == 0 ? m.JsonName : path + "." + m.JsonName;
                var inner = DictionaryValueType(memberType) ?? ElementType(memberType);
                var (candidate, candidatePath) = inner is not null ? (inner, memberPath + "[]") : (memberType, memberPath);
                if (candidate == target) found.Add(candidatePath);
                else if (IsComposite(candidate)) Visit(candidate, candidatePath, onPath);
            }
            onPath.Remove(type);
        }
    }
}
