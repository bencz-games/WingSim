using System.Globalization;
using System.Xml.Linq;

namespace WingSim.FgImport;

/// <summary>
/// Reads FlightGear <c>PropertyList</c> files into a tree of paths and leaf values: <c>include=</c> attributes (the
/// included file first, the including file overriding), <c>n=</c> indices (else the occurrence count of the name under
/// its parent), <c>type=</c> (bool, int, double, string). Enough for an aircraft's initial property values and its
/// list of property-rule files; aliases are not followed.
/// </summary>
public sealed class PropertyListReader(Func<string, string?> resolveInclude)
{
    /// <summary>Leaf values by canonical path (<c>/a[0]/b[1]</c>): numbers, bools as 1/0; strings kept apart.</summary>
    public SortedDictionary<string, double> Numbers { get; } = new(StringComparer.Ordinal);

    /// <summary>Leaves holding non-numeric strings.</summary>
    public SortedDictionary<string, string> Strings { get; } = new(StringComparer.Ordinal);

    /// <summary>Leaves declared as <c>type="int"</c> or <c>type="bool"</c> (writes to them truncate in FlightGear).</summary>
    public SortedDictionary<string, string> Types { get; } = new(StringComparer.Ordinal);

    /// <summary>Reads a file into the tree, at <paramref name="rootPath"/> (canonical, empty for the root).</summary>
    /// <param name="file">The PropertyList file.</param>
    /// <param name="rootPath">Where its root maps.</param>
    public void Read(string file, string rootPath = "")
    {
        var doc = XDocument.Load(file);
        var root = doc.Root ?? throw new InvalidDataException($"{file}: empty.");
        ReadElement(root, rootPath, Path.GetDirectoryName(file)!);
    }

    private void ReadElement(XElement element, string path, string directory)
    {
        if ((string?)element.Attribute("include") is { } include)
        {
            string? includePath = resolveInclude(include) ?? Path.Combine(directory, include);
            if (File.Exists(includePath))
            {
                var inc = XDocument.Load(includePath).Root;
                if (inc is not null)
                    ReadElement(inc, path, Path.GetDirectoryName(includePath)!);
            }
        }
        var counters = new Dictionary<string, int>(StringComparer.Ordinal);
        bool hasChildren = false;
        foreach (var child in element.Elements())
        {
            hasChildren = true;
            string name = child.Name.LocalName;
            int index;
            if ((string?)child.Attribute("n") is { } n && int.TryParse(n, NumberStyles.Integer, CultureInfo.InvariantCulture, out int explicitIndex))
            {
                index = explicitIndex;
                counters[name] = Math.Max(counters.GetValueOrDefault(name), explicitIndex + 1);
            }
            else
            {
                index = counters.GetValueOrDefault(name);
                counters[name] = index + 1;
            }
            ReadElement(child, $"{path}/{name}[{index}]", directory);
        }
        if (hasChildren || path.Length == 0)
            return;
        string text = element.Value.Trim();
        string? type = (string?)element.Attribute("type");
        if (type is "int" or "bool" or "long")
            Types[path] = type;
        if (type == "bool" || text is "true" or "false")
        {
            Numbers[path] = text == "true" || text == "1" ? 1.0 : 0.0;
            Strings.Remove(path);
            return;
        }
        if (type != "string" && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
        {
            Numbers[path] = type is "int" or "long" ? Math.Truncate(value) : value;
            Strings.Remove(path);
            return;
        }
        if (text.Length > 0)
        {
            Strings[path] = text;
            Numbers.Remove(path);
        }
    }

    /// <summary>The string values of the children named <paramref name="name"/> under <paramref name="parentPrefix"/>, by path.</summary>
    /// <param name="parentPrefix">Canonical prefix.</param>
    /// <returns>Matching entries.</returns>
    public IEnumerable<KeyValuePair<string, string>> StringsUnder(string parentPrefix) =>
        Strings.Where(kv => kv.Key.StartsWith(parentPrefix, StringComparison.Ordinal));
}
