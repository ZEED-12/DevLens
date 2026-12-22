using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DevLens.CodeIntelligence;

public record ManifestResult(List<(string Name, string? Version)> Packages, List<string> Frameworks, string? EntryHint);

/// <summary>يقرأ ملفات الحزم (csproj / package.json / requirements.txt) بمحلّلات حقيقية (XML/JSON).</summary>
public static class ManifestParser
{
    public static ManifestResult? Parse(string fileName, string text)
    {
        try
        {
            if (fileName.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)) return Csproj(text);
            if (fileName.Equals("package.json", StringComparison.OrdinalIgnoreCase)) return PackageJson(text);
            if (fileName.Equals("requirements.txt", StringComparison.OrdinalIgnoreCase)) return Requirements(text);
            var lines = text.Split('\n').Select(l => l.Trim()).ToList();
            switch (fileName.ToLowerInvariant())
            {
                case "go.mod": return new(lines.Select(l => Regex.Match(l, @"^(?:require\s+)?([\w.\-]+\.[\w.\-]+/[\w.\-/]+)\s+(v[\w.\-+]+)")).Where(m => m.Success).Select(m => (m.Groups[1].Value, (string?)m.Groups[2].Value)).ToList(), new() { "Go module" }, null);
                case "cargo.toml": return new(Toml(lines, l => l.Contains("dependencies")), new() { "Rust/Cargo" }, null);
                case "pyproject.toml":
                    {
                        var pk = Toml(lines, l => l.Contains("poetry") && l.Contains("dependencies"));
                        var m = Regex.Match(text, @"^dependencies\s*=\s*\[(.*?)^\s*\]", RegexOptions.Singleline | RegexOptions.Multiline);
                        if (m.Success) foreach (Match d in Regex.Matches(m.Groups[1].Value, "[\"']([\\w.\\-]+)(?:\\[[^\\]]*\\])?\\s*([^\"';]*)")) pk.Add((d.Groups[1].Value, d.Groups[2].Value.Trim() is { Length: > 0 } v ? v : null));
                        return new(pk, new(), null);
                    }
                case "pom.xml": { var x = XDocument.Parse(text); return new(x.Descendants().Where(e => e.Name.LocalName == "dependency").Select(e => (string.Join(":", e.Elements().Where(c => c.Name.LocalName is "groupId" or "artifactId").Select(c => c.Value)), e.Elements().FirstOrDefault(c => c.Name.LocalName == "version")?.Value)).ToList(), new() { "Maven" }, null); }
                case "build.gradle" or "build.gradle.kts": return new(Regex.Matches(text, @"(?:implementation|api|compileOnly)\s*\(?\s*[""']([\w.\-]+:[\w.\-]+):([\w.\-]+)").Select(m => (m.Groups[1].Value, (string?)m.Groups[2].Value)).ToList(), new() { "Gradle" }, null);
            }
        }
        catch (Exception ex) when (ex is JsonException or System.Xml.XmlException) { }
        return null;
    }

    static List<(string, string?)> Toml(List<string> lines, Func<string, bool> section)
    {
        var r = new List<(string, string?)>(); bool on = false;
        foreach (var l in lines)
        {
            if (l.StartsWith('[')) { on = section(l); continue; }
            var m = on ? Regex.Match(l, @"^([\w\-]+)\s*=\s*(?:""([^""]*)""|\{.*?version\s*=\s*""([^""]*)"")?") : Match.Empty;
            if (m.Success && m.Groups[1].Value != "python") r.Add((m.Groups[1].Value, m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Success ? m.Groups[3].Value : null));
        }
        return r;
    }

    static ManifestResult Csproj(string text)
    {
        var doc = XDocument.Parse(text);
        var pk = doc.Descendants("PackageReference")
            .Select(e => ((string?)e.Attribute("Include") ?? "", (string?)e.Attribute("Version") ?? e.Element("Version")?.Value))
            .Where(x => x.Item1 != "").ToList();
        var fw = new List<string>();
        if (doc.Root?.Attribute("Sdk")?.Value.EndsWith(".Web") == true) fw.Add("ASP.NET Core");
        if (doc.Descendants("UseWPF").Any(e => e.Value.Equals("true", StringComparison.OrdinalIgnoreCase))) fw.Add("WPF");
        if (doc.Descendants("UseWindowsForms").Any(e => e.Value.Equals("true", StringComparison.OrdinalIgnoreCase))) fw.Add("WinForms");
        var tf = doc.Descendants().FirstOrDefault(e => e.Name.LocalName is "TargetFramework" or "TargetFrameworks")?.Value;
        if (tf != null) fw.Add(".NET " + tf);
        return new(pk, fw, null);
    }

    static ManifestResult PackageJson(string text)
    {
        using var d = JsonDocument.Parse(text);
        var pk = new List<(string, string?)>();
        foreach (var sect in new[] { "dependencies", "devDependencies" })
            if (d.RootElement.TryGetProperty(sect, out var o) && o.ValueKind == JsonValueKind.Object)
                foreach (var p in o.EnumerateObject()) pk.Add((p.Name, p.Value.GetString()));
        string? main = d.RootElement.TryGetProperty("main", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
        return new(pk, FrameworksFromNames(pk.Select(p => p.Item1)), main);
    }

    static ManifestResult Requirements(string text)
    {
        var pk = new List<(string, string?)>();
        foreach (var raw in text.Split('\n'))
        {
            var l = raw.Trim(); if (l.Length == 0 || l.StartsWith('#') || l.StartsWith('-')) continue;
            var m = Regex.Match(l, @"^(?<n>[A-Za-z0-9_.\-]+)\s*(?:[=<>~!]=?\s*(?<v>[^\s;#]+))?");
            if (m.Success) pk.Add((m.Groups["n"].Value, m.Groups["v"].Success ? m.Groups["v"].Value : null));
        }
        return new(pk, FrameworksFromNames(pk.Select(p => p.Item1)), null);
    }

    static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["react"] = "React", ["vue"] = "Vue", ["@angular/core"] = "Angular", ["express"] = "Express", ["next"] = "Next.js",
        ["svelte"] = "Svelte", ["electron"] = "Electron", ["django"] = "Django", ["flask"] = "Flask", ["fastapi"] = "FastAPI",
        ["numpy"] = "NumPy", ["torch"] = "PyTorch", ["tensorflow"] = "TensorFlow", ["pytest"] = "pytest",
    };
    static List<string> FrameworksFromNames(IEnumerable<string> names) =>
        names.Where(Known.ContainsKey).Select(n => Known[n]).Distinct().ToList();
}
