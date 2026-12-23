using System.IO.MemoryMappedFiles;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.ProjectDecompiler;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;

namespace DevLens.ReverseEngineering;

public record Capability(string Name, string Evidence);

/// <summary>جلسة على ملف تنفيذي: نظرة عامة، دوال، نصوص، من يستخدم ماذا، فك ‎.NET إلى C#، مقارنة، وتحويل إلى مشروع. لا يشغّل الملف أبداً.</summary>
public sealed class BinarySession
{
    public const long MaxBytes = 600_000_000;
    public readonly string FilePath; public readonly BinaryReport Report; readonly byte[] _b; readonly Lazy<NativeImage?> _nat; readonly Lazy<CSharpDecompiler?> _cs; readonly Lazy<List<string>> _str; public readonly bool Managed, Bundle; public readonly string Container = "";
    static readonly object Gate = new(); static BinarySession? _last; static (string, long, long) _key;
    public static BinarySession Open(string path)
    {
        var fi = new FileInfo(path); if (!fi.Exists) throw new InvalidOperationException("File not found."); if (fi.Length > MaxBytes) throw new InvalidOperationException("File is larger than 600 MB."); var k = (fi.FullName.ToLowerInvariant(), fi.Length, fi.LastWriteTimeUtc.Ticks);
        lock (Gate) { if (_last == null || _key != k) { _last = new BinarySession(fi.FullName); _key = k; } return _last; }
    }
    BinarySession(string path)
    {
        FilePath = path; _b = File.ReadAllBytes(path); Report = PeAnalyzer.Analyze(path); Managed = Report.DotNet.Count > 0; Bundle = !Managed && FindBundle(path) > 0; Container = Detect();
        _nat = new(() => NativeImage.Load(_b)); _cs = new(() => { if (!Managed) return null; try { return new CSharpDecompiler(path, Settings()); } catch (Exception e) when (e is MetadataFileNotSupportedException or BadImageFormatException or IOException) { return null; } }); _str = new(() => PeAnalyzer.AllStrings(_b));
    }
    static DecompilerSettings Settings() => new(ICSharpCode.Decompiler.CSharp.LanguageVersion.Latest) { ThrowOnAssemblyResolveErrors = false };
    public NativeImage? Native => Managed ? null : _nat.Value; public List<string> Strings => _str.Value;
    static long FindBundle(string p) { try { using var m = MemoryMappedFile.CreateFromFile(p, FileMode.Open, null, 0, MemoryMappedFileAccess.Read); using var v = m.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read); return SingleFileBundle.IsBundle(v, out var o) ? o : 0; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; } }
    bool Has(string s) => _b.AsSpan().IndexOf(Encoding.ASCII.GetBytes(s)) >= 0;
    string? Asar() { if (FilePath.EndsWith(".asar", StringComparison.OrdinalIgnoreCase)) return FilePath; var a = Path.Combine(Path.GetDirectoryName(FilePath)!, "resources", "app.asar"); return File.Exists(a) ? a : null; }
    string? SideDll() { var d = Path.ChangeExtension(FilePath, ".dll"); return !Managed && !Bundle && FilePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(d) && PeAnalyzer.Analyze(d).DotNet.Count > 0 ? d : null; }
    /// <summary>مشغّل صغير، والبرنامج نفسه مكتبة أكبر منه بكثير وبنفس الاسم (مثل Spotify.exe وSpotify.dll).</summary>
    string? BigDll() { var d = Path.ChangeExtension(FilePath, ".dll"); return !Managed && !Bundle && FilePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(d) && new FileInfo(d).Length is var n && n > 4 * new FileInfo(FilePath).Length && n < MaxBytes ? d : null; }
    ProgramKind? _kind; bool _kindRead; public ProgramKind? Kind { get { if (!_kindRead) { _kindRead = true; if (FilePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) _kind = ProgramKind.Detect(FilePath); } return _kind; } }
    string? CoreFile() => Asar() != null || SideDll() != null || Managed || Bundle ? null : BigDll() ?? (Kind?.Core is { } c && new FileInfo(c).Length < MaxBytes ? c : null);
    string Detect()
    {
        if (Managed) return ".NET assembly (full C# recovery possible)"; if (Bundle) return ".NET single-file app (its assemblies can be extracted and decompiled)"; if (Asar() != null) return "Electron app (JavaScript source in app.asar)"; if (Kind is { } kd && BigDll() == null) return kd.Name + (kd.Core != null ? $"; its code is in {Path.GetFileName(kd.Core)}" : "");
        if (SideDll() is { } d) return $".NET launcher; the real code is in {Path.GetFileName(d)}"; if (BigDll() is { } big) return $"small launcher; the real program is in {Path.GetFileName(big)}"; if (Has("MEI\x0c\x0b\x0a\x0b\x0e")) return "PyInstaller (Python program)"; if (Has("Nullsoft.NSIS")) return "NSIS installer"; if (Has("Inno Setup Setup Data")) return "Inno Setup installer";
        if (Has("Go build ID:") || Has("Go buildinf:")) return "Go program"; if (Has("/rustc/")) return "Rust program"; if (Has("UnityPlayer")) return "Unity game launcher"; return "native code";
    }

    static readonly (string Cap, string Rx)[] Caps =
    {
        ("Network", @"!(WSAStartup|connect|send|recv|getaddrinfo|InternetOpen|InternetConnect|HttpSendRequest|WinHttp\w+|URLDownloadToFile)"), ("Files", @"!(CreateFile|WriteFile|DeleteFile|MoveFile|FindFirstFile)"), ("Registry", @"!Reg(SetValue|CreateKey|OpenKey|QueryValue|DeleteKey)"),
        ("Starts programs", @"!(CreateProcess|ShellExecute|WinExec|system$)"), ("Another process's memory", @"!(WriteProcessMemory|ReadProcessMemory|VirtualAllocEx|CreateRemoteThread|NtMapViewOfSection|QueueUserAPC)"), ("Keyboard/mouse capture", @"!(SetWindowsHookEx|GetAsyncKeyState|GetKeyboardState|RegisterRawInputDevices)"),
        ("Screen capture", @"!(BitBlt|GetDC$|CreateCompatibleBitmap|PrintWindow)"), ("Encryption", @"!(Crypt(Encrypt|Decrypt|AcquireContext|ProtectData|UnprotectData)|BCrypt\w+)"), ("Services / drivers", @"!(CreateService|OpenSCManager|StartService|DeviceIoControl|NtLoadDriver)"),
        ("Debugger checks", @"!(IsDebuggerPresent|CheckRemoteDebuggerPresent|NtQueryInformationProcess|OutputDebugString)"), ("Loads code at runtime", @"!(LoadLibrary|GetProcAddress|LdrLoadDll)"), ("Graphics", @"^(d3d|dxgi|opengl|vulkan|d2d1)"), ("Clipboard", @"!(OpenClipboard|GetClipboardData|SetClipboardData)"), ("Raises privileges", @"!(AdjustTokenPrivileges|LookupPrivilegeValue|OpenProcessToken)"),
    };
    /// <summary>القدرات مع الدليل: اسم الدالة المستوردة، ومن يناديها إن عُرف.</summary>
    public List<Capability> Capabilities()
    {
        var api = Report.Imports.SelectMany(i => i.Functions.Select(f => Path.GetFileNameWithoutExtension(i.Dll).ToLowerInvariant() + "!" + f)).ToList(); var users = new Dictionary<string, List<string>>();
        if (Native is { } n) { api = api.Concat(n.ImportNames).DistinctBy(a => a.ToLowerInvariant()).ToList(); foreach (var f in n.Funcs.Values) foreach (var a in f.Apis) { var k = a[(a.IndexOf('!') + 1)..]; if (!users.TryGetValue(k, out var l)) users[k] = l = new(); if (l.Count < 3 && !f.Name.StartsWith("j_")) l.Add(f.Name); } }
        var r = new List<Capability>(); foreach (var (cap, rx) in Caps) { var hit = api.Where(a => Regex.IsMatch(a, rx.StartsWith("!") ? rx + "(Ex)?(A|W)?$" : rx, RegexOptions.IgnoreCase)).Select(a => a[(a.IndexOf('!') + 1)..]).Distinct().Take(4).ToList(); if (hit.Count > 0) r.Add(new(cap, string.Join(", ", hit.Select(h => users.TryGetValue(h, out var u) && u.Count > 0 ? $"{h} ← {u[0]}" : h)))); }
        if (Managed && _cs.Value is { } c) { var ns = c.TypeSystem.MainModule.MetadataFile.Metadata.TypeReferences.Select(t => c.TypeSystem.MainModule.MetadataFile.Metadata.GetTypeReference(t)).Select(t => c.TypeSystem.MainModule.MetadataFile.Metadata.GetString(t.Namespace) + "." + c.TypeSystem.MainModule.MetadataFile.Metadata.GetString(t.Name)).ToHashSet(); foreach (var (cap, rx) in new[] { ("Network", @"^System\.Net\."), ("Files", @"^System\.IO\.(File|Directory)"), ("Registry", @"^Microsoft\.Win32\.Registry"), ("Starts programs", @"^System\.Diagnostics\.Process$"), ("Encryption", @"^System\.Security\.Cryptography\."), ("Loads code at runtime", @"^System\.Reflection\.(Assembly|Emit)"), ("Calls native code", @"DllImport|Marshal$") }) { var h = ns.Where(x => Regex.IsMatch(x, rx)).Take(3).ToList(); if (h.Count > 0) r.Add(new(cap, string.Join(", ", h))); } }
        return r;
    }

    /// <summary>أهم ما في الملف بأقل نص ممكن.</summary>
    public string Overview()
    {
        var r = Report; var s = new StringBuilder($"{Path.GetFileName(FilePath)} · {r.Format} {r.Kind} {r.Architecture} · {r.Size / 1024.0 / 1024:F2} MB · {Container}\nSHA-256 {r.Sha256}\n"); if (r.Error != null) s.AppendLine("Error: " + r.Error);
        if (r.VersionInfo.Count > 0) s.AppendLine(string.Join(" · ", r.VersionInfo.Take(4))); s.Append(string.Join("\n", r.Security.Take(2))).AppendLine();
        var hot = r.Sections.Where(x => x.Entropy > 7.2 && x.RawSize > 4096 || x.Flags.Contains('W') && x.Flags.Contains('X')).Select(x => $"{x.Name} {x.Flags} entropy {x.Entropy:F1}").ToList(); if (hot.Count > 0) s.AppendLine("Packed/unusual sections: " + string.Join(", ", hot));
        var caps = Capabilities(); if (caps.Count > 0) { s.AppendLine("\nCan do (import evidence, not proof of use):"); foreach (var c in caps) s.AppendLine($"- {c.Name}: {c.Evidence}"); }
        if (Managed) { s.AppendLine("\n" + r.DotNet[0]); var t = Types("").ToList(); s.AppendLine($"{t.Count} types; namespaces: " + string.Join(", ", t.GroupBy(x => x.Contains('.') ? x[..x.LastIndexOf('.')] : "(none)").OrderByDescending(g => g.Count()).Take(10).Select(g => $"{g.Key} {g.Count()}"))); }
        else if (Native is { } n) { s.AppendLine($"\n{n.Funcs.Count:N0} functions{(n.Truncated ? " (limit reached)" : "")}. Worth reading first:"); foreach (var f in Rank(n, "").Take(10)) s.AppendLine("- " + Line(f)); }
        var net = Strings.Where(x => Regex.IsMatch(x, @"https?://[\w.\-]+\.\w{2,}", RegexOptions.IgnoreCase) && !Regex.IsMatch(x, "schemas.microsoft|w3.org|digicert|verisign|sectigo|globalsign", RegexOptions.IgnoreCase)).Take(8).Select(x => x.Length > 90 ? x[..90] + "…" : x).ToList(); if (net.Count > 0) s.AppendLine("\nAddresses: " + string.Join(" · ", net));
        var pdb = r.DebugInfo.FirstOrDefault(d => d.StartsWith("PDB")); if (pdb != null) s.AppendLine(pdb); s.AppendLine("\nNot executed: runtime behaviour is unknown."); return s.ToString();
    }
    static string Line(NativeFunction f) => $"{f.Name} {f.Size}b ×{f.CalledBy}" + (f.Apis.Count > 0 ? " → " + string.Join(", ", f.Apis.Take(4).Select(a => a[(a.IndexOf('!') + 1)..])) : "") + (f.Strings.Count > 0 ? " \"" + string.Join("\" \"", f.Strings.Take(2).Select(x => x.Length > 40 ? x[..40] + "…" : x)) + "\"" : "");
    static IEnumerable<NativeFunction> Rank(NativeImage n, string q)
    {
        var l = n.Funcs.Values.Where(f => !f.Name.StartsWith("j_") && f.Size > 12); if (q != "") l = l.Where(f => f.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || f.Apis.Any(a => a.Contains(q, StringComparison.OrdinalIgnoreCase)) || f.Strings.Any(x => x.Contains(q, StringComparison.OrdinalIgnoreCase)));
        return l.OrderByDescending(f => f.Apis.Count * 3 + Math.Min(12, f.Strings.Count) * 2 + (f.Exported ? 3 : 0) + (f.Name == "entry_point" ? 4 : 0) + Math.Min(10, f.CalledBy) + Math.Min(5, f.Branches / 8)).ThenBy(f => f.Va);
    }

    public string Functions(string q, int limit = 40)
    {
        if (Managed) { var t = Types(q).ToList(); return t.Count == 0 ? "No types match." : $"{t.Count} types\n" + string.Join("\n", t.Take(limit * 2)); }
        if (Native is not { } n) return "No disassembler for this format/CPU (x86/x64 PE and ELF only)."; var all = Rank(n, q).ToList(); return all.Count == 0 ? "No functions match." : $"{all.Count} functions\n" + string.Join("\n", all.Take(limit).Select(Line));
    }
    public string FindStrings(string q, int limit = 60)
    {
        var l = (q == "" ? Strings.Where(PeAnalyzer.IsInteresting) : Strings.Where(s => s.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList(); if (l.Count == 0) return "No strings match.";
        return $"{l.Count} strings\n" + string.Join("\n", l.Take(limit).Select(s => { var t = s.Length > 160 ? s[..160] + "…" : s; var u = q != "" && Native is { } n ? n.Funcs.Values.Where(f => f.Strings.Contains(s)).Take(3).Select(f => f.Name).ToList() : new(); return t + (u.Count > 0 ? "   ← " + string.Join(", ", u) : ""); }));
    }
    /// <summary>من يستخدم دالة نظام، أو نص، أو دالة داخلية.</summary>
    public string Uses(string q)
    {
        if (q == "") return "Give a name, API or text."; if (Managed) return DotNetUses(q); if (Native is not { } n) return "Not available for this format.";
        var direct = n.Find(q); var l = (direct != null && direct.Name.Equals(q, StringComparison.OrdinalIgnoreCase) ? n.Callers(direct) : Rank(n, q)).Take(30).ToList(); return l.Count == 0 ? "No users found." : string.Join("\n", l.Select(Line));
    }

    public IEnumerable<string> Types(string q)
    {
        if (_cs.Value is not { } c) yield break; foreach (var t in c.TypeSystem.MainModule.TypeDefinitions) if (!t.Name.StartsWith('<') && (q == "" || t.FullName.Contains(q, StringComparison.OrdinalIgnoreCase) || t.Members.Any(m => m.Name.Contains(q, StringComparison.OrdinalIgnoreCase)))) yield return t.ReflectionName;
    }
    /// <summary>‎.NET: صنف أو صنف.دالة ← C#. غيرها: الدالة مختصرة (flow) أو كاملة (asm).</summary>
    public string Code(string name, bool full = false)
    {
        if (!Managed) { if (Native is not { } n) return "No disassembler for this format/CPU."; var f = n.Find(name); return f == null ? "Function not found." : n.Render(f, full) + (n.Callers(f).Take(6).Select(c => c.Name).ToList() is { Count: > 0 } cb ? "; called by " + string.Join(", ", cb) : ""); }
        if (_cs.Value is not { } c) return "Could not open the .NET metadata (protected or damaged).";
        var types = c.TypeSystem.MainModule.TypeDefinitions.ToList(); ITypeDefinition? T(string x) => types.FirstOrDefault(t => t.ReflectionName == x || t.FullName == x) ?? types.FirstOrDefault(t => t.Name == x);
        var type = T(name); string? mem = null; if (type == null && name.Contains('.')) { mem = name[(name.LastIndexOf('.') + 1)..]; type = T(name[..name.LastIndexOf('.')]); }
        if (type == null) { mem = name; type = types.FirstOrDefault(t => t.Methods.Any(m => m.Name == name)); } if (type == null) return "Type or method not found.";
        try
        {
            if (mem != null) { var hs = type.Members.Where(m => m.Name == mem).Select(m => m.MetadataToken).ToList(); return hs.Count == 0 ? $"No member {mem} in {type.FullName}." : c.DecompileAsString(hs); }
            if (full || type.Members.Count() <= 6) return c.DecompileAsString(type.MetadataToken);
            return $"{type.Kind} {type.FullName}{(type.DirectBaseTypes.Any() ? " : " + string.Join(", ", type.DirectBaseTypes.Select(b => b.Name)) : "")}\n" + string.Join("\n", type.Members.Where(m => !m.Name.StartsWith('<')).Select(m => "  " + (m is IMethod x ? $"{x.ReturnType.Name} {x.Name}({string.Join(", ", x.Parameters.Select(p => p.Type.Name + " " + p.Name))})" : $"{m.ReturnType.Name} {m.Name}"))) + "\n(ask for Type.Method to see its code)";
        }
        catch (DecompilerException e) { return "Could not decompile (possibly obfuscated): " + e.InnerException?.Message; }
    }
    string DotNetUses(string q)
    {
        var md = _cs.Value?.TypeSystem.MainModule.MetadataFile.Metadata; if (md == null) return "Not available."; var pe = _cs.Value!.TypeSystem.MainModule.MetadataFile; var want = new HashSet<int>();
        string TN(EntityHandle h) => h.Kind switch { HandleKind.TypeReference => md.GetString(md.GetTypeReference((TypeReferenceHandle)h).Name), HandleKind.TypeDefinition => md.GetString(md.GetTypeDefinition((TypeDefinitionHandle)h).Name), _ => "" };
        foreach (var h in md.MemberReferences) { var m = md.GetMemberReference(h); if ((TN(m.Parent) + "." + md.GetString(m.Name)).Contains(q, StringComparison.OrdinalIgnoreCase)) want.Add(Tok(h)); } foreach (var h in md.MethodDefinitions) { var m = md.GetMethodDefinition(h); if ((TN(m.GetDeclaringType()) + "." + md.GetString(m.Name)).Contains(q, StringComparison.OrdinalIgnoreCase)) want.Add(Tok(h)); }
        for (int i = 1; i < md.GetHeapSize(HeapIndex.UserString);) { var h = MetadataTokens.UserStringHandle(i); var s = md.GetUserString(h); if (s.Contains(q, StringComparison.OrdinalIgnoreCase)) want.Add(0x70000000 | i); var nx = md.GetNextHandle(h); if (nx.IsNil) break; i = MetadataTokens.GetHeapOffset(nx); }
        if (want.Count == 0) return "Nothing matches."; var res = new List<string>();
        foreach (var h in md.MethodDefinitions)
        {
            var m = md.GetMethodDefinition(h); if (m.RelativeVirtualAddress == 0) continue; byte[]? il; try { il = pe.GetMethodBody(m.RelativeVirtualAddress).GetILBytes(); } catch (BadImageFormatException) { continue; } if (il == null) continue;
            for (int i = 1; i + 4 <= il.Length; i++) if (il[i - 1] is 0x28 or 0x6F or 0x73 or 0x72 or 0x06 or 0x07 && want.Contains(BitConverter.ToInt32(il, i))) { res.Add(TN(m.GetDeclaringType()) + "." + md.GetString(m.Name)); break; }
            if (res.Count >= 40) break;
        }
        return res.Count == 0 ? "No users found." : string.Join("\n", res.Distinct());
        static int Tok(EntityHandle h) => MetadataTokens.GetToken(h);
    }

    /// <summary>فرق نسختين: ما الذي أُضيف أو حُذف أو تغيّر.</summary>
    public static string Compare(string a, string b)
    {
        var x = new BinarySession(Path.GetFullPath(a)); var y = new BinarySession(Path.GetFullPath(b)); var s = new StringBuilder($"{Path.GetFileName(a)} ({x.Report.Size:N0}) → {Path.GetFileName(b)} ({y.Report.Size:N0}){(x.Report.Sha256 == y.Report.Sha256 ? "  IDENTICAL" : "")}\n");
        void D(string t, IEnumerable<string> p, IEnumerable<string> q) { var (pp, qq) = (p.ToHashSet(), q.ToHashSet()); var add = qq.Except(pp).ToList(); var rem = pp.Except(qq).ToList(); if (add.Count + rem.Count == 0) return; s.AppendLine($"{t}: +{add.Count} −{rem.Count}"); foreach (var i in add.Take(15)) s.AppendLine("  + " + (i.Length > 120 ? i[..120] : i)); foreach (var i in rem.Take(15)) s.AppendLine("  - " + (i.Length > 120 ? i[..120] : i)); }
        D("Imports", x.Report.Imports.SelectMany(i => i.Functions.Select(f => i.Dll + "!" + f)), y.Report.Imports.SelectMany(i => i.Functions.Select(f => i.Dll + "!" + f)));
        if (x.Managed && y.Managed) { static Dictionary<string, string> M(BinarySession z) { var r = new Dictionary<string, string>(); var c = z._cs.Value; if (c == null) return r; foreach (var t in c.TypeSystem.MainModule.TypeDefinitions) foreach (var m in t.Methods.Where(m => !m.MetadataToken.IsNil)) { var d = c.TypeSystem.MainModule.MetadataFile.Metadata.GetMethodDefinition((MethodDefinitionHandle)m.MetadataToken); string h = ""; if (d.RelativeVirtualAddress != 0) try { h = Shape(c.TypeSystem.MainModule.MetadataFile.GetMethodBody(d.RelativeVirtualAddress).GetILBytes() ?? Array.Empty<byte>()); } catch (BadImageFormatException) { } r.TryAdd($"{t.FullName}.{m.Name}({string.Join(",", m.Parameters.Select(p => p.Type.Name))})", h); } return r; } var (m1, m2) = (M(x), M(y)); D("Methods", m1.Keys, m2.Keys); var ch = m1.Where(k => m2.TryGetValue(k.Key, out var v) && v != k.Value).Select(k => k.Key).ToList(); s.AppendLine($"Changed methods: {ch.Count}"); foreach (var c in ch.Take(40)) s.AppendLine("  ~ " + c); }
        else if (x.Native is { } n1 && y.Native is { } n2) { var h1 = n1.Funcs.Values.Select(f => f.Hash).ToHashSet(); var h2 = n2.Funcs.Values.Select(f => f.Hash).ToHashSet(); s.AppendLine($"Functions: {n1.Funcs.Count} → {n2.Funcs.Count}. New or changed in the second file:"); foreach (var f in Rank(n2, "").Where(f => !h1.Contains(f.Hash)).Take(30)) s.AppendLine("  ~ " + Line(f)); s.AppendLine($"Only in the first file: {n1.Funcs.Values.Count(f => !h2.Contains(f.Hash))}"); }
        D("Strings", x.Strings.Where(PeAnalyzer.IsInteresting), y.Strings.Where(PeAnalyzer.IsInteresting)); return s.ToString();
        // الأرقام الداخلية (tokens) تتغير مع كل بناء، فنتجاهلها ونقارن شكل التعليمات
        static string Shape(byte[] il) { var o = new StringBuilder(); for (int i = 0; i < il.Length; i++) { o.Append(il[i].ToString("x2")); if (il[i] is 0x28 or 0x6F or 0x73 or 0x72 or 0x7B or 0x7D or 0x7E or 0x80 or 0x8D or 0x74 or 0x75 or 0xD0 or 0x8C or 0xA5) i += 4; } return Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(o.ToString())))[..16]; }
    }

    /// <summary>بعض البرامج (مثل Discord) لها مشغّل صغير، والبرنامج الحقيقي في مجلد app-الإصدار بجانبه. نرجع مسار الحقيقي.</summary>
    public static string RealProgram(string path)
    {
        var d = Path.GetDirectoryName(Path.GetFullPath(path)); if (d == null || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return path;
        try { return Directory.GetDirectories(d, "app-*").Select(x => (F: Path.Combine(x, Path.GetFileName(path)), V: Version.TryParse(Path.GetFileName(x)[4..].Split('-')[0], out var v) ? v : null)).Where(x => x.V != null && File.Exists(x.F)).OrderByDescending(x => x.V).Select(x => x.F).FirstOrDefault() ?? path; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return path; }
    }

    /// <summary>البرنامج كاملاً: نسخة طبق الأصل في original، والكود المسترجع بجانبها كمشروع يُفتح ويُعدّل ويُبنى.</summary>
    public string ExportProject(string dir, CancellationToken ct = default)
    {
        if (RealProgram(FilePath) is var real && !real.Equals(FilePath, StringComparison.OrdinalIgnoreCase)) return Open(real).ExportProject(dir, ct);
        if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any()) throw new InvalidOperationException("The target folder is not empty."); Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "BINARY.md"), $"# {Path.GetFileName(FilePath)}\n\n{Overview()}"); int copied = AppRecovery.CopyOriginal(FilePath, dir, ct); string what;
        var core = CoreFile() is { } big ? new BinarySession(big) : this; if (Kind is { } kd) File.AppendAllText(Path.Combine(dir, "BINARY.md"), $"\n\n## Kind: {kd.Name}\n\n{kd.Note}"); if (core != this) File.AppendAllText(Path.Combine(dir, "BINARY.md"), $"\n\n# {Path.GetFileName(core.FilePath)}\n\nThe launcher above starts this file. This is the real program.\n\n{core.Overview()}"); if (Managed) what = Full(FilePath, dir, "original", ct);
        else if (Bundle) what = FromBundle(dir, ct);
        else if (Asar() is { } a) what = Electron(a, dir, ct);
        else if (SideDll() is { } d) what = Full(d, dir, "original", ct);
        else if (Kind?.ManagedMain is { } mm) what = Kind.Name + ": " + Full(mm, dir, Path.Combine("original", Path.GetRelativePath(ProgramKind.Root(FilePath), Path.GetDirectoryName(mm)!)), ct);
        else if (Kind?.Pack is { } pack) { try { what = $"{Kind.Name}: {GodotPack.Extract(pack, Path.Combine(dir, "assets"), ct)} game file(s) taken out of the pack into assets"; } catch (InvalidOperationException e) { what = Kind.Name + ": " + e.Message; } }
        else if (File.Exists(Path.Combine(Path.GetDirectoryName(FilePath)!, "resources", "app", "package.json"))) what = "Electron app; its JavaScript is in app/files";
        else if (core.Native is { } n)
        {
            var order = n.Funcs.Values.Where(f => !f.Name.StartsWith("j_")).OrderBy(f => f.Va).Take(30000).ToList(); int k = 0; Directory.CreateDirectory(Path.Combine(dir, "code"));
            foreach (var g in order.Chunk(150)) { ct.ThrowIfCancellationRequested(); File.WriteAllText(Path.Combine(dir, "code", $"part{++k:000}_{g[0].Va:X}.asm"), string.Join("\n", g.Select(f => n.Render(f, false, 250)))); }
            File.WriteAllText(Path.Combine(dir, "strings.md"), string.Join("\n", core.Strings.Where(s => s.Length >= 6).Take(40000))); File.WriteAllText(Path.Combine(dir, "imports.md"), string.Join("\n", core.Report.Imports.Select(i => $"## {i.Dll}\n{string.Join(", ", i.Functions)}"))); what = $"{order.Count} functions as readable assembly from {Path.GetFileName(core.FilePath)} (native code has no original source to recover)";
        }
        else what = "no readable code for this format";
        var edit = EditableApp.Make(dir, FilePath, Kind, ct); int left = File.Exists(Path.Combine(dir, "LEFT_OUT.md")) ? File.ReadLines(Path.Combine(dir, "LEFT_OUT.md")).Count(l => l.StartsWith("- ")) : 0;
        return $"exact copy of {copied} file(s); {(Kind is { Core: not null } or { Name: not null, ManagedMain: null, Pack: null } ? Kind!.Name + "; " : "")}{what}" + (edit.Text != "" ? "; " + edit.Text : "") + (left > 0 ? $"; your sign-in data was not copied ({left} item(s), see LEFT_OUT.md)" : "");
    }
    string Full(string file, string dir, string store, CancellationToken ct)
    {
        // نقرأ من النسخة إن وُجدت مكتباته فيها، وإلا من مكانه الأصلي
        var r = AppRecovery.Recover(file, dir, store, ct); if (r.Problems.Count > 0) File.WriteAllText(Path.Combine(dir, "PROBLEMS.md"), "# What could not be recovered\n\n" + string.Join("\n", r.Problems.Take(200).Select(p => "- " + p))); return r.ToString();
    }
    /// <summary>برنامج ملف واحد: نفك محتواه في unpacked ثم نسترجعه مثل أي تطبيق.</summary>
    string FromBundle(string dir, CancellationToken ct)
    {
        using var m = MemoryMappedFile.CreateFromFile(FilePath, FileMode.Open, null, 0, MemoryMappedFileAccess.Read); using var v = m.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read); SingleFileBundle.IsBundle(v, out var off); var man = SingleFileBundle.ReadManifest(v, off); var tmp = Path.GetFullPath(Path.Combine(dir, "unpacked")); Directory.CreateDirectory(tmp); long total = 0;
        foreach (var e in man.Entries)
        {
            ct.ThrowIfCancellationRequested(); var full = Path.GetFullPath(Path.Combine(tmp, e.RelativePath)); if (!full.StartsWith(tmp + "\\", StringComparison.OrdinalIgnoreCase) || e.RelativePath.Contains(':')) throw new InvalidOperationException("Unsafe path in the bundle."); if ((total += Math.Max(e.Size, 0)) > 2L << 30) throw new InvalidOperationException("The bundle is larger than 2 GB."); Directory.CreateDirectory(Path.GetDirectoryName(full)!); using var src = m.CreateViewStream(e.Offset, e.CompressedSize > 0 ? e.CompressedSize : e.Size, MemoryMappedFileAccess.Read); using var o = File.Create(full);
            if (e.CompressedSize > 0) { using var df = new System.IO.Compression.DeflateStream(src, System.IO.Compression.CompressionMode.Decompress); var buf = new byte[81920]; long left = e.Size; int r; while (left > 0 && (r = df.Read(buf, 0, (int)Math.Min(buf.Length, left))) > 0) { o.Write(buf, 0, r); left -= r; } } else src.CopyTo(o);
        }
        var cfg = Directory.GetFiles(tmp, "*.runtimeconfig.json").FirstOrDefault(); var main = cfg == null ? "" : Path.Combine(tmp, Path.GetFileName(cfg)[..^".runtimeconfig.json".Length] + ".dll"); if (!File.Exists(main)) main = Path.Combine(tmp, Path.GetFileNameWithoutExtension(FilePath) + ".dll"); if (!File.Exists(main)) throw new InvalidOperationException("The main program inside the bundle was not found."); return Full(main, dir, "unpacked", ct);
    }
    /// <summary>تطبيق Electron: كل ملفاته مع مكتباته، والملفات غير المضغوطة، وطريقة تشغيله.</summary>
    string Electron(string asar, string dir, CancellationToken ct)
    {
        dir = Path.Combine(dir, "app"); int n = ExtractAsar(asar, dir, ct); var un = asar + ".unpacked"; if (Directory.Exists(un)) foreach (var f in Directory.EnumerateFiles(un, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true })) { ct.ThrowIfCancellationRequested(); var to = Path.Combine(dir, Path.GetRelativePath(un, f)); Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Copy(f, to, true); n++; }
        var ver = Regex.Match(string.Join("\n", Strings.Where(s => s.Contains("Electron/"))), @"Electron/(\d+\.\d+\.\d+)").Groups[1].Value; File.WriteAllText(Path.Combine(Path.GetDirectoryName(dir)!, "RUN.md"), $"# Run it\n\nThe untouched program is in `original`. To run the readable code in `app`:\n\n```\nnpx electron{(ver == "" ? "" : "@" + ver)} app\n```\n\nIt needs Node.js. Parts that the program downloads later, or keeps in the user's profile, are not in its folder.\n"); return $"{n} JavaScript app files";
    }
    public static int ExtractAsar(string asar, string dir, CancellationToken ct = default)
    {
        using var fs = File.OpenRead(asar); var h = new byte[16]; fs.ReadExactly(h); int hs = BitConverter.ToInt32(h, 4), js = BitConverter.ToInt32(h, 12); if (js is <= 0 or > 200_000_000 || js > fs.Length) throw new InvalidOperationException("Invalid asar file."); var j = new byte[js]; fs.ReadExactly(j); long data = 8L + hs; int n = 0; long total = 0;
        void Walk(JsonElement files, string rel, int depth)
        {
            if (depth > 60) return;
            foreach (var f in files.EnumerateObject())
            {
                ct.ThrowIfCancellationRequested(); var r = rel == "" ? f.Name : rel + "/" + f.Name; if (f.Name is "" or "." or "..") continue; if (f.Value.TryGetProperty("files", out var sub)) { Walk(sub, r, depth + 1); continue; }
                if (!f.Value.TryGetProperty("offset", out var o) || !f.Value.TryGetProperty("size", out var sz)) continue; long size = sz.GetInt64(), at = data + long.Parse(o.GetString()!); if (size < 0 || at < data || at + size > fs.Length || (total += size) > 2L << 30 || ++n > 200_000) throw new InvalidOperationException("Damaged asar file.");
                var full = Path.GetFullPath(Path.Combine(dir, r)); if (!full.StartsWith(Path.GetFullPath(dir).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) || f.Name.Contains(':')) throw new InvalidOperationException("Unsafe path in asar."); Directory.CreateDirectory(Path.GetDirectoryName(full)!); fs.Position = at; using var w = File.Create(full); var buf = new byte[81920]; while (size > 0) { int g = fs.Read(buf, 0, (int)Math.Min(buf.Length, size)); if (g == 0) break; w.Write(buf, 0, g); size -= g; }
            }
        }
        Walk(JsonDocument.Parse(j, new JsonDocumentOptions { MaxDepth = 256 }).RootElement.GetProperty("files"), "", 0); return n;
    }
}
