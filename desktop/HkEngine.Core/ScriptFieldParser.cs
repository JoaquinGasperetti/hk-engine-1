using System.Text.RegularExpressions;

namespace HkEngine.Core;

public sealed record ScriptFieldInfo(string TypeName, string Name, string DefaultValue);

public static partial class ScriptFieldParser
{
    [GeneratedRegex(
        @"(?:\[SerializeField\]\s*(?:private\s+|protected\s+)?|public\s+)(int|float|double|bool|string)\s+([A-Za-z_]\w*)(?:\s*=\s*([^;]+))?\s*;",
        RegexOptions.Multiline)]
    private static partial Regex FieldPattern();

    public static List<ScriptFieldInfo> ParseFields(string sourceCode)
    {
        var fields = new List<ScriptFieldInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in FieldPattern().Matches(sourceCode))
        {
            var typeName = match.Groups[1].Value;
            var fieldName = match.Groups[2].Value;
            if (!seen.Add(fieldName)) continue;

            var rawDefault = match.Groups[3].Success ? match.Groups[3].Value.Trim() : "";
            var normalized = typeName switch
            {
                "float" => rawDefault.TrimEnd('f', 'F'),
                "double" => rawDefault.TrimEnd('d', 'D'),
                "string" => rawDefault.Trim().Trim('"'),
                "bool" => string.IsNullOrWhiteSpace(rawDefault) ? "false" : rawDefault.ToLowerInvariant(),
                _ => string.IsNullOrWhiteSpace(rawDefault) ? "0" : rawDefault
            };

            fields.Add(new ScriptFieldInfo(typeName, fieldName, normalized));
        }
        return fields;
    }

    public static List<ScriptFieldInfo> ParseFile(string fullPath)
    {
        if (!File.Exists(fullPath)) return [];
        try { return ParseFields(File.ReadAllText(fullPath)); }
        catch { return []; }
    }
}
