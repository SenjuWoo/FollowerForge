using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace FollowerForge.Cli.Core;

/// <summary>
/// The doc comments of the Domain types, read from the XML file the compiler writes. They describe
/// the properties in `fforge schema`, so the text lives in one place: next to the property.
/// </summary>
internal static partial class DomainDocs
{
    private static readonly Lazy<IReadOnlyDictionary<string, XElement>> Members = new(Load);

    /// <summary>A property's comment, or null. A positional record parameter is documented on its type.</summary>
    public static string? ForProperty(MemberInfo member)
    {
        var type = member.DeclaringType?.FullName?.Replace('+', '.');
        if (type is null) return null;
        if (Members.Value.TryGetValue($"P:{type}.{member.Name}", out var own)) return Text(own.Element("summary"));
        return Members.Value.TryGetValue($"T:{type}", out var owner)
            ? Text(owner.Elements("param").FirstOrDefault(p => (string?)p.Attribute("name") == member.Name))
            : null;
    }

    /// <summary>"Value: meaning" for each documented value of an enum, or null when none is documented.</summary>
    public static string? ForEnum(Type type)
    {
        var values = Enum.GetNames(type)
            .Select(name => (name, text: Members.Value.TryGetValue($"F:{type.FullName}.{name}", out var e) ? Text(e.Element("summary")) : null))
            .Where(v => v.text is not null)
            .Select(v => $"{v.name}: {v.text}")
            .ToList();
        return values.Count == 0 ? null : string.Join(" ", values);
    }

    private static IReadOnlyDictionary<string, XElement> Load()
    {
        using var stream = typeof(DomainDocs).Assembly.GetManifestResourceStream("FollowerForge.Domain.xml")
            ?? throw new InvalidOperationException("The build did not embed FollowerForge.Domain.xml.");
        return XDocument.Load(stream).Descendants("member").ToDictionary(m => (string)m.Attribute("name")!, m => m);
    }

    private static string? Text(XElement? element)
    {
        if (element is null) return null;
        foreach (var reference in element.Descendants().Where(e => e.Name.LocalName is "see" or "paramref").ToList())
        {
            var target = (string?)reference.Attribute("cref") ?? (string?)reference.Attribute("name") ?? (string?)reference.Attribute("langword") ?? "";
            reference.ReplaceWith(target[(target.LastIndexOf('.') + 1)..]);
        }
        var text = Whitespace().Replace(element.Value, " ").Trim();
        return text.Length == 0 ? null : text;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
