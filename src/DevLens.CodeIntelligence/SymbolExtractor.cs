using System.Text.RegularExpressions;
using DevLens.Core;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DevLens.CodeIntelligence;

public record ExtractedSymbol(string Name, string? Container, SymbolKind Kind, int StartLine, int EndLine, string? Signature, string Origin);
public record ExtractedImport(string Target, bool IsExternal);
public record ExtractionResult(List<ExtractedSymbol> Symbols, List<ExtractedImport> Imports);

/// <summary>C# عبر Roslyn (AST حقيقي). باقي اللغات بتعبيرات نمطية ومُعلَّمة Origin="heuristic".</summary>
public static class SymbolExtractor
{
    public static ExtractionResult Extract(string language, string text) => language switch
    {
        "C#" => ExtractCSharp(text),
        "" => new(new(), new()),
        _ => ExtractRegex(language, text),
    };

    static ExtractionResult ExtractCSharp(string text)
    {
        var syms = new List<ExtractedSymbol>(); var imps = new List<ExtractedImport>();
        var tree = CSharpSyntaxTree.ParseText(text);
        var root = tree.GetRoot();
        int Line(Microsoft.CodeAnalysis.SyntaxNode n) => tree.GetLineSpan(n.Span).StartLinePosition.Line + 1;
        int EndLine(Microsoft.CodeAnalysis.SyntaxNode n) => tree.GetLineSpan(n.Span).EndLinePosition.Line + 1;
        string? Container(Microsoft.CodeAnalysis.SyntaxNode n) =>
            n.Ancestors().OfType<BaseTypeDeclarationSyntax>().FirstOrDefault()?.Identifier.Text;

        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case UsingDirectiveSyntax u when u.Name != null:
                    var t = u.Name.ToString();
                    imps.Add(new(t, t.StartsWith("System") || t.StartsWith("Microsoft")));
                    break;
                case BaseNamespaceDeclarationSyntax ns:
                    syms.Add(new(ns.Name.ToString(), null, SymbolKind.Namespace, Line(ns), EndLine(ns), null, "parser")); break;
                case TypeDeclarationSyntax td:
                    var k = td is InterfaceDeclarationSyntax ? SymbolKind.Interface : td is StructDeclarationSyntax || td is RecordDeclarationSyntax { ClassOrStructKeyword.Text: "struct" } ? SymbolKind.Struct : SymbolKind.Class;
                    syms.Add(new(td.Identifier.Text, Container(td.Parent!), k, Line(td), EndLine(td), $"{td.Identifier}{td.TypeParameterList}{(td.BaseList != null ? " " + td.BaseList : "")}", "parser")); break;
                case EnumDeclarationSyntax en:
                    syms.Add(new(en.Identifier.Text, Container(en.Parent!), SymbolKind.Enum, Line(en), EndLine(en), null, "parser")); break;
                case MethodDeclarationSyntax m:
                    syms.Add(new(m.Identifier.Text, Container(m), SymbolKind.Method, Line(m), EndLine(m), $"{m.ReturnType} {m.Identifier}{m.ParameterList}", "parser")); break;
                case ConstructorDeclarationSyntax c:
                    syms.Add(new(c.Identifier.Text, Container(c), SymbolKind.Method, Line(c), EndLine(c), $"{c.Identifier}{c.ParameterList}", "parser")); break;
                case PropertyDeclarationSyntax p:
                    syms.Add(new(p.Identifier.Text, Container(p), SymbolKind.Property, Line(p), EndLine(p), $"{p.Type} {p.Identifier}", "parser")); break;
            }
        }
        return new(syms, imps);
    }

    record Rule(Regex Re, SymbolKind Kind);
    static readonly RegexOptions O = RegexOptions.Compiled | RegexOptions.Multiline;
    static readonly TimeSpan Max = TimeSpan.FromSeconds(3); // ملف خبيث أو ضخم لا يعلّق الفهرسة
    static Rule R(string p, SymbolKind k) => new(new Regex(p, O, Max), k);
    static readonly Regex PyImport = new(@"^\s*(?:from\s+(?<m>[\w.]+)\s+import|import\s+(?<m2>[\w.]+))", O);
    static readonly Regex JsImport = new(@"(?:import\s[^'""\n]*?from\s+|import\s+|require\(\s*)['""](?<m>[^'""]+)['""]", O);
    static readonly Regex JavaImport = new(@"^\s*import\s+(?:static\s+)?(?<m>[\w.]+)", O);
    static readonly Regex GoImport = new(@"^\s*(?:import\s+)?(?:\w+\s+)?""(?<m>[\w./\-]+)""\s*$", O);
    static readonly Regex RustUse = new(@"^\s*(?:pub\s+)?use\s+(?<m>[\w:]+)", O);
    static readonly Regex CInclude = new(@"^\s*#\s*include\s*[<""](?<m>[^>""]+)", O);
    static readonly Regex LuaReq = new(@"require\s*\(?\s*(?<m>[^)\n]+?)\s*\)?\s*$", O);

    static readonly Dictionary<string, Rule[]> Rules = new()
    {
        ["Python"] = new[] { R(@"^\s*class\s+(?<n>\w+)", SymbolKind.Class), R(@"^\s*(?:async\s+)?def\s+(?<n>\w+)", SymbolKind.Function) },
        ["JavaScript"] = JsRules(), ["TypeScript"] = JsRules(true),
        ["Java"] = JavaRules(), ["Kotlin"] = new[] { R(@"\b(?:class|interface|object)\s+(?<n>\w+)", SymbolKind.Class), R(@"\bfun\s+(?:<[^>]+>\s*)?(?:[\w.]+\.)?(?<n>\w+)\s*\(", SymbolKind.Function) },
        ["Go"] = new[] { R(@"^func\s+(?:\([^)]*\)\s*)?(?<n>\w+)", SymbolKind.Function), R(@"^type\s+(?<n>\w+)\s+(?:struct|interface)", SymbolKind.Struct) },
        ["Rust"] = new[] { R(@"^\s*(?:pub(?:\([^)]*\))?\s+)?(?:async\s+)?fn\s+(?<n>\w+)", SymbolKind.Function), R(@"^\s*(?:pub\s+)?(?:struct|enum|trait)\s+(?<n>\w+)", SymbolKind.Struct) },
        ["Lua"] = LuaRules(), ["Luau"] = LuaRules(),
        ["C++"] = CRules(), ["C"] = CRules(), ["Shader"] = CRules(), ["Objective-C"] = CRules(),
        ["PHP"] = new[] { R(@"^\s*(?:abstract\s+|final\s+)?(?:class|interface|trait|enum)\s+(?<n>\w+)", SymbolKind.Class), R(@"\bfunction\s+&?(?<n>\w+)\s*\(", SymbolKind.Function) },
        ["Ruby"] = new[] { R(@"^\s*(?:class|module)\s+(?<n>[\w:]+)", SymbolKind.Class), R(@"^\s*def\s+(?:self\.)?(?<n>\w+[?!]?)", SymbolKind.Function) },
        ["Swift"] = new[] { R(@"\b(?:class|struct|enum|protocol|actor|extension)\s+(?<n>\w+)", SymbolKind.Class), R(@"\bfunc\s+(?<n>\w+)", SymbolKind.Function) },
        ["Dart"] = new[] { R(@"^\s*(?:abstract\s+)?(?:class|mixin|enum|extension)\s+(?<n>\w+)", SymbolKind.Class), R(@"^\s*(?:static\s+)?[\w<>?\[\]]+\s+(?<n>\w+)\s*\([^;{)]*\)\s*(?:async\s*)?\{", SymbolKind.Function) },
        ["Scala"] = new[] { R(@"\b(?:class|object|trait)\s+(?<n>\w+)", SymbolKind.Class), R(@"\bdef\s+(?<n>\w+)", SymbolKind.Function) },
        ["Zig"] = new[] { R(@"\bfn\s+(?<n>\w+)\s*\(", SymbolKind.Function), R(@"\bconst\s+(?<n>\w+)\s*=\s*(?:packed\s+|extern\s+)?struct\b", SymbolKind.Struct) },
        ["GDScript"] = new[] { R(@"^\s*class(?:_name)?\s+(?<n>\w+)", SymbolKind.Class), R(@"^\s*(?:static\s+)?func\s+(?<n>\w+)", SymbolKind.Function) },
        ["Elixir"] = new[] { R(@"^\s*defmodule\s+(?<n>[\w.]+)", SymbolKind.Class), R(@"^\s*defp?\s+(?<n>\w+[?!]?)", SymbolKind.Function) },
        ["PowerShell"] = new[] { R(@"^\s*function\s+(?<n>[\w\-]+)", SymbolKind.Function) }, ["Shell"] = new[] { R(@"^\s*(?:function\s+)?(?<n>[\w\-]+)\s*\(\)\s*\{", SymbolKind.Function) },
        ["Assembly"] = new[] { R(@"^(?<n>[A-Za-z_?@$.][\w?@$.!:<>~]*):", SymbolKind.Function) }, ["Vue"] = JsRules(true), ["Svelte"] = JsRules(true),
    };
    static Rule[] JsRules(bool ts = false)
    {
        var l = new List<Rule> {
            R(@"\bclass\s+(?<n>\w+)", SymbolKind.Class),
            R(@"\bfunction\s*\*?\s+(?<n>\w+)", SymbolKind.Function),
            R(@"\b(?:const|let|var)\s+(?<n>\w+)\s*=\s*(?:async\s*)?(?:\([^)]*\)|\w+)\s*=>", SymbolKind.Function) };
        if (ts) { l.Add(R(@"\binterface\s+(?<n>\w+)", SymbolKind.Interface)); l.Add(R(@"\benum\s+(?<n>\w+)", SymbolKind.Enum)); }
        return l.ToArray();
    }
    static Rule[] JavaRules() => new[] {
        R(@"\b(?:class|interface|enum)\s+(?<n>\w+)", SymbolKind.Class),
        R(@"^\s*(?:public|private|protected)\s+(?:static\s+)?(?:final\s+)?[\w<>\[\],.?\s]+?\s+(?<n>\w+)\s*\([^;{]*\)\s*(?:throws\s+[\w.,\s]+)?\{", SymbolKind.Method) };
    static Rule[] LuaRules() => new[] { R(@"\bfunction\s+(?<n>[\w.:]+)\s*\(", SymbolKind.Function), R(@"^\s*local\s+function\s+(?<n>\w+)", SymbolKind.Function) };
    static Rule[] CRules() => new[] { R(@"\b(?:class|struct)\s+(?<n>\w+)\s*(?:[:{]|$)", SymbolKind.Class), R(@"^[\w:<>*&\s]+?\s+[*&]?(?<n>\w+)\s*\([^;{)]*\)\s*(?:const\s*)?\{", SymbolKind.Function) };

    /// <summary>نهاية الكتلة: مسافة بادئة (Python…)، أو end (Lua/Ruby)، أو أقواس مع تجاهل النصوص والتعليقات.</summary>
    static int BlockEnd(string lang, string t, List<int> ls, int ln, Func<int, int> lineOf)
    {
        const int MaxLines = 3000; int last = Math.Min(ls.Count, ln + MaxLines);
        string L(int n) => t[ls[n - 1]..(n < ls.Count ? ls[n] - 1 : t.Length)].TrimEnd('\r');
        static int Ind(string s) { int i = 0, w = 0; for (; i < s.Length && (s[i] == ' ' || s[i] == '\t'); i++) w += s[i] == '\t' ? 4 : 1; return w; }
        if (lang is "Python" or "GDScript")
        {
            int b = Ind(L(ln)), end = ln, k = ln, depth = 0;
            for (; k <= last; k++) { foreach (var ch in L(k)) depth += ch is '(' or '[' ? 1 : ch is ')' or ']' ? -1 : 0; if (depth <= 0) break; } // توقيع على عدة أسطر
            for (k++; k <= last; k++) { var s = L(k); if (s.Trim().Length == 0) continue; if (Ind(s) <= b) break; end = k; }
            return Math.Max(end, ln);
        }
        if (lang == "Assembly") { for (int k = ln + 1; k <= last; k++) { var s = L(k); if (s.Length > 0 && !char.IsWhiteSpace(s[0]) && s[0] is not (';' or '#')) return k - 1; } return last; }
        if (lang is "Lua" or "Luau" or "Ruby" or "Elixir")
        {
            int b = Ind(L(ln)); if (Regex.IsMatch(L(ln), @"\bend\b\s*[),;]*\s*$")) return ln;
            for (int k = ln + 1; k <= last; k++) { var s = L(k); if (Ind(s) <= b && Regex.IsMatch(s, @"^\s*end\b")) return k; }
            return ln;
        }
        int d = 0, stop = last < ls.Count ? ls[last] : t.Length; bool open = false;
        for (int i = ls[ln - 1]; i < stop; i++)
        {
            char c = t[i], n = i + 1 < t.Length ? t[i + 1] : '\0';
            if (c == '/' && n == '/') { i = t.IndexOf('\n', i); if (i < 0) break; continue; }
            if (c == '/' && n == '*') { i = t.IndexOf("*/", i + 2, StringComparison.Ordinal); if (i < 0) break; i++; continue; }
            if (c is '"' or '`' || (c == '\'' && lang is not ("Rust" or "C" or "C++"))) { int j = i + 1; while (j < stop && t[j] != c && (c == '`' || t[j] != '\n')) j += t[j] == '\\' ? 2 : 1; i = j; continue; }
            if (c == '\'' && i + 2 < t.Length) { if (t[i + 2] == '\'') i += 2; else if (n == '\\' && i + 3 < t.Length && t[i + 3] == '\'') i += 3; continue; }
            if (c == '{') { d++; open = true; } else if (c == '}') { if (--d <= 0 && open) return lineOf(i); }
            else if (c == ';' && !open && d == 0) return lineOf(i);
        }
        return ln;
    }

    static ExtractionResult ExtractRegex(string lang, string text)
    {
        var syms = new List<ExtractedSymbol>(); var imps = new List<ExtractedImport>();
        if (text.Length > 12_000_000) return new(syms, imps);
        var lineStarts = new List<int> { 0 };
        for (int i = 0; i < text.Length; i++) if (text[i] == '\n') lineStarts.Add(i + 1);
        int LineOf(int idx) { int lo = 0, hi = lineStarts.Count - 1; while (lo < hi) { int mid = (lo + hi + 1) / 2; if (lineStarts[mid] <= idx) lo = mid; else hi = mid - 1; } return lo + 1; }

                if (Rules.TryGetValue(lang, out var rules))
            foreach (var r in rules)
                try
                {
                    foreach (Match m in r.Re.Matches(text))
                    {
                        var g = m.Groups["n"]; if (!g.Success) continue;
                        int ln = LineOf(g.Index), ls = lineStarts[ln - 1];
                        if (g.Value is "if" or "for" or "while" or "switch" or "catch" or "return" or "else" or "in" or "do") continue;
                        int le = ln < lineStarts.Count ? lineStarts[ln] - 1 : text.Length;
                        var head = text[ls..Math.Min(le, ls + 240)].Trim();
                        if (head.StartsWith("//") || head.StartsWith('*') || head.StartsWith("--") || (head.StartsWith('#') && lang is "Python" or "Ruby" or "Shell")) continue;
                        syms.Add(new(g.Value, null, r.Kind, ln, BlockEnd(lang, text, lineStarts, ln, LineOf), head.TrimEnd('{', ' '), "heuristic"));
                    }
                }
                catch (RegexMatchTimeoutException) { }
        // الحاوية = أقرب صنف يحيط بالدالة
        var types = syms.Where(x => x.Kind is SymbolKind.Class or SymbolKind.Struct or SymbolKind.Interface && x.EndLine > x.StartLine).ToList();
        if (types.Count is > 0 and < 3000)
            for (int i = 0; i < syms.Count; i++)
            {
                var x = syms[i]; if (x.Kind is not (SymbolKind.Function or SymbolKind.Method)) continue;
                var c = types.Where(t => t.StartLine < x.StartLine && t.EndLine >= x.EndLine).MaxBy(t => t.StartLine); if (c != null) syms[i] = x with { Container = c.Name };
            }
        Regex? ir = lang switch
        {
            "Python" => PyImport, "JavaScript" or "TypeScript" or "Vue" or "Svelte" => JsImport, "Java" or "Kotlin" => JavaImport,
            "Go" => GoImport, "Rust" => RustUse, "C" or "C++" => CInclude, "Lua" or "Luau" => LuaReq, _ => null
        };
        if (ir != null)
            foreach (Match m in ir.Matches(text))
            {
                if (lang is "C" or "C++") { var q = m.Value.Contains('"'); imps.Add(new(m.Groups["m"].Value, !q)); continue; }
                var t = m.Groups["m"].Success ? m.Groups["m"].Value : m.Groups["m2"].Success ? m.Groups["m2"].Value : "";
                if (t.Length == 0 || t.Length > 200) continue;
                bool ext = lang switch
                {
                    "JavaScript" or "TypeScript" or "Vue" or "Svelte" => !t.StartsWith('.') && !t.StartsWith('/'),
                    "Python" => !t.StartsWith('.'),
                    "C" or "C++" => t.Contains('<') || !t.Contains('.'),
                    "Lua" or "Luau" => false,
                    _ => true
                };
                imps.Add(new(t, ext));
            }
        return new(syms.DistinctBy(s => (s.Name, s.StartLine)).ToList(), imps.DistinctBy(i => i.Target).ToList());
    }
}
