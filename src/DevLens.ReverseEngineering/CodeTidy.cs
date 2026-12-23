using System.Text;
using System.Text.RegularExpressions;

namespace DevLens.ReverseEngineering;

/// <summary>
/// يوزّع كود JavaScript وCSS المضغوط على أسطر حتى يُقرأ ويُعدّل. يضيف أسطراً ومسافات فقط، وفي مواضع لا تغيّر المعنى:
/// بعد { و ; والفاصلة، وقبل }. إذا لم يفهم الملف يرجعه كما هو.
/// </summary>
public static class CodeTidy
{
    static readonly HashSet<string> BeforeRegex = new() { "return", "typeof", "case", "in", "of", "delete", "void", "throw", "new", "else", "do", "instanceof", "yield", "await" };
    static bool Packed(string s) { int run = 0; foreach (var c in s) if (c == '\n') run = 0; else if (++run > 500) return true; return false; }
    static bool Word(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' or '#' || c > 0x7f;
    static void Line(StringBuilder o, int depth) { while (o.Length > 0 && o[^1] == ' ') o.Length--; if (o.Length > 0 && o[^1] != '\n') o.Append('\n'); o.Append(' ', Math.Min(depth, 40) * 2); }

    public static string Js(string s)
    {
        if (!Packed(s)) return s; var o = new StringBuilder(s.Length + s.Length / 3); var st = new Stack<char>(); int i = 0, depth = 0, n = s.Length; char prev = '\0'; string word = ""; bool regexOk = true, inline = false; if (s.StartsWith("#!")) while (i < n && s[i] != '\n') o.Append(s[i++]);
        // الأقواس: { كتلة، o كائن، T داخل نص `${}`، ( عادي، c شرط if/while/for، [ مصفوفة
        bool Template() { while (i < n) { var c = s[i++]; o.Append(c); if (c == '\\' && i < n) o.Append(s[i++]); else if (c == '`') return true; else if (c == '$' && i < n && s[i] == '{') { o.Append(s[i++]); st.Push('T'); return true; } } return false; }
        while (i < n)
        {
            var c = s[i];
            if (c is '"' or '\'')
            {
                int j = i + 1; while (j < n && s[j] != c) { if (s[j] == '\n') return s; j += s[j] == '\\' ? (j + 2 < n && s[j + 1] == '\r' && s[j + 2] == '\n' ? 3 : 2) : 1; } if (j >= n) return s; o.Append(s, i, j - i + 1); i = j + 1; prev = '"'; word = ""; regexOk = false; continue;
            }
            if (c == '`') { o.Append(c); i++; if (!Template()) return s; bool open = o[^1] == '{'; prev = open ? '{' : '"'; word = ""; regexOk = open; continue; }
            if (c == '/' && i + 1 < n && s[i + 1] == '/') { while (i < n && s[i] != '\n') o.Append(s[i++]); continue; }
            if (c == '/' && i + 1 < n && s[i + 1] == '*') { int j = s.IndexOf("*/", i + 2, StringComparison.Ordinal); if (j < 0) return s; o.Append(s, i, j + 2 - i); i = j + 2; continue; }
            if (c == '/' && regexOk)
            {
                int j = i + 1; bool cls = false; while (j < n && (cls || s[j] != '/')) { if (s[j] == '\n') return s; if (s[j] == '\\') j++; else if (s[j] == '[') cls = true; else if (s[j] == ']') cls = false; j++; } if (j >= n) return s; j++; while (j < n && char.IsAsciiLetter(s[j])) j++; o.Append(s, i, j - i); i = j; prev = '"'; word = ""; regexOk = false; continue;
            }
            if (c is '\n' or '\r') { i++; if (c == '\n') Line(o, depth); continue; }
            if (c is ' ' or '\t') { i++; if (o.Length > 0 && o[^1] is not ('\n' or ' ')) o.Append(' '); continue; }
            if (Word(c) || c == '\\') { int j = i; while (j < n && (Word(s[j]) || s[j] == '\\')) j++; word = s[i..j]; o.Append(word); i = j; regexOk = prev != '.' && BeforeRegex.Contains(word); if (prev == '.') word = "."; prev = 'a'; continue; }
            i++;
            switch (c)
            {
                case '(': st.Push(word is "if" or "while" or "for" or "with" ? 'c' : '('); o.Append(c); regexOk = true; break;
                case '[': st.Push('['); o.Append(c); regexOk = true; break;
                case ')': case ']': if (st.Count == 0 || (st.Peek() is '(' or 'c') != (c == ')') || st.Peek() is '{' or 'o' or 'T') return s; regexOk = st.Pop() == 'c'; o.Append(c); break;
                case '{':
                    bool block = prev is '\0' or ')' or ';' or '{' or '}' || prev == '>' || prev == 'a' && !BeforeRegex.Except(new[] { "else", "do" }).Contains(word); st.Push(block ? '{' : 'o'); o.Append(c); regexOk = true;
                    int k = i; while (k < n && k < i + 60 && (Word(s[k]) || s[k] is ',' or ':' or '.' or ' ' or '!' or '=')) k++; inline = k < n && s[k] == '}'; if (!inline) { depth++; Line(o, depth); while (i < n && s[i] is ' ' or '\t') i++; }
                    break;
                case '}':
                    if (st.Count == 0) return s; var b = st.Pop(); if (b == 'T') { o.Append(c); if (!Template()) return s; bool open = o[^1] == '{'; prev = open ? '{' : '"'; word = ""; regexOk = open; continue; }
                    if (b is not ('{' or 'o')) return s; if (!inline) { depth--; Line(o, depth); } inline = false; o.Append(c); regexOk = b == '{'; if (b == '{' && i < n && Word(s[i]) && (st.Count == 0 || st.Peek() == '{')) Line(o, depth); break;
                case ';': case ',': o.Append(c); regexOk = true; if (!inline && (st.Count == 0 || st.Peek() is '{' or 'o') && !(i < n && s[i] is '\r' or '\n')) { Line(o, depth); while (i < n && s[i] is ' ' or '\t') i++; } break;
                default: o.Append(c); regexOk = !(c is '+' or '-' && prev == c && i >= 2 && s[i - 2] == c); if (c == '.') regexOk = false; break;
            }
            prev = c; word = "";
        }
        return st.Count == 0 ? o.ToString() : s;
    }

    public static string Css(string s)
    {
        if (!Packed(s)) return s; var o = new StringBuilder(s.Length + s.Length / 4); int depth = 0, par = 0;
        for (int i = 0; i < s.Length; i++)
        {
            var c = s[i]; if (c == '\\' && i + 1 < s.Length) { o.Append(c).Append(s[++i]); continue; } if (c is '"' or '\'') { int j = i + 1; while (j < s.Length && s[j] != c) j += s[j] == '\\' ? 2 : 1; if (j >= s.Length) return s; o.Append(s, i, j - i + 1); i = j; continue; } if (c == '/' && i + 1 < s.Length && s[i + 1] == '*') { int j = s.IndexOf("*/", i + 2, StringComparison.Ordinal); if (j < 0) return s; o.Append(s, i, j + 2 - i); i = j + 1; continue; }
            if (c == '(') par++; else if (c == ')') par--; if (par > 0) { o.Append(c); continue; } if (c == '}') { depth--; Line(o, Math.Max(depth, 0)); } o.Append(c); if (c == '{') depth++; if (c is '{' or '}' or ';') Line(o, Math.Max(depth, 0));
        }
        return depth == 0 && par == 0 ? o.ToString() : s;
    }
}
