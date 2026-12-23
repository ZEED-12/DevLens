using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ICSharpCode.BamlDecompiler;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.ProjectDecompiler;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using ICSharpCode.Decompiler.Util;

namespace DevLens.ReverseEngineering;

/// <summary>
/// يسترجع تطبيق ‎.NET كاملاً كحلّ (solution) ينبني: كود كل أجزائه، واجهات XAML، الموارد، المكتبات، والملفات المرافقة.
/// لا يشغّل البرنامج، ولا يغيّر إشعارات الحقوق والتراخيص الموجودة فيه.
/// </summary>
public static class AppRecovery
{
    public sealed record Result(List<string> Projects, List<string> Libraries, int Screens, int SideFiles, List<string> Problems)
    {
        public override string ToString() => $"{Projects.Count} C# project(s), {Screens} screen(s), {Libraries.Count} librar(ies), {SideFiles} other file(s)" + (Problems.Count > 0 ? $", {Problems.Count} problem(s)" : "");
    }

    /// <summary>أكبر برنامج ننسخه كاملاً. الأكبر منه يُرفض بدل نسخه ناقصاً.</summary>
    const long MaxCopy = 200L << 30; const int MaxCopyFiles = 100_000;
    static readonly Lazy<(HashSet<string> Core, HashSet<string> Desk, HashSet<string> Web)> Fx = new(() =>
    {
        var core = Path.GetDirectoryName(typeof(object).Assembly.Location)!; var shared = Path.GetDirectoryName(Path.GetDirectoryName(core)); HashSet<string> Names(params string[] dirs) => dirs.Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*.dll")).Select(f => Path.GetFileNameWithoutExtension(f)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string[] Of(string n) => shared != null && Directory.Exists(Path.Combine(shared, n)) ? Directory.GetDirectories(Path.Combine(shared, n)) : Array.Empty<string>();
        return (Names(core), Names(Of("Microsoft.WindowsDesktop.App")), Names(Of("Microsoft.AspNetCore.App")));
    });
    static bool FrameworkName(string n, bool desk, bool web) => Fx.Value.Core.Contains(n) || desk && Fx.Value.Desk.Contains(n) || web && Fx.Value.Web.Contains(n) || n is "mscorlib" or "netstandard" or "WindowsBase" || Regex.IsMatch(n, @"^(PresentationCore|PresentationFramework|PresentationUI|System\.Private\.|System\.Windows\.Forms|System\.Drawing$|System\.Xaml$|System\.Web$|WindowsFormsIntegration|UIAutomation|ReachFramework|DirectWriteForwarder)", RegexOptions.IgnoreCase);
    static readonly Regex RuntimeNative = new(@"^(coreclr|clr\w+|hostfxr|hostpolicy|mscor\w+|createdump|System\.\w[\w.]*\.Native|Microsoft\.DiaSymReader\.Native.*|api-ms-win-.*|ucrtbase|PresentationNative.*|wpfgfx.*|vcruntime140_cor3|D3DCompiler_47_cor3|PenImc_cor3)$", RegexOptions.IgnoreCase);
    /// <summary>من deps.json: أي ملفات جزء من ‎.NET نفسه، وأيها مكتبات جاءت مع البرنامج.</summary>
    static (HashSet<string> Runtime, HashSet<string> Packages)? Deps(string file)
    {
        if (!File.Exists(file)) return null; try
        {
            using var d = JsonDocument.Parse(File.ReadAllText(file)); var rt = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var pk = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in d.RootElement.GetProperty("targets").EnumerateObject()) foreach (var l in t.Value.EnumerateObject()) foreach (var k in new[] { "runtime", "native", "runtimeTargets" }) if (l.Value.TryGetProperty(k, out var g)) foreach (var f in g.EnumerateObject()) (l.Name.StartsWith("runtimepack.") ? rt : pk).Add(Path.GetFileName(f.Name)); return (rt, pk);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    static PEFile? Load(string f) { try { return new PEFile(f, PEStreamOptions.PrefetchEntireImage); } catch (Exception e) when (e is MetadataFileNotSupportedException or BadImageFormatException or IOException or UnauthorizedAccessException) { return null; } }
    /// <summary>مجلد تطبيق حقيقي، وليس «التنزيلات» أو سطح المكتب حيث الملفات المجاورة لا علاقة لها بالبرنامج.</summary>
    static bool IsAppFolder(string dir, string main)
    {
        static string P(Environment.SpecialFolder f) => Environment.GetFolderPath(f).TrimEnd('\\'); var full = Path.GetFullPath(dir).TrimEnd('\\'); if (Path.GetPathRoot(full)?.TrimEnd('\\') == full) return false; var home = P(Environment.SpecialFolder.UserProfile); var win = P(Environment.SpecialFolder.Windows); var local = P(Environment.SpecialFolder.LocalApplicationData);
        if (new[] { home, Path.Combine(home, "Downloads"), P(Environment.SpecialFolder.DesktopDirectory), P(Environment.SpecialFolder.MyDocuments), Path.GetTempPath().TrimEnd('\\'), local, Path.Combine(local, "Programs"), P(Environment.SpecialFolder.ApplicationData), P(Environment.SpecialFolder.ProgramFiles), P(Environment.SpecialFolder.ProgramFilesX86) }.Any(x => full.Equals(x, StringComparison.OrdinalIgnoreCase)) || win != "" && full.StartsWith(win, StringComparison.OrdinalIgnoreCase)) return false;
        return new[] { ".deps.json", ".exe.config", ".runtimeconfig.json" }.Any(e => File.Exists(Path.Combine(dir, main + e))) || Directory.Exists(Path.Combine(dir, "resources")) || Directory.EnumerateFiles(dir, "*.dll").Any() || Directory.EnumerateFiles(dir, "unins*.exe").Any() || Path.GetFileName(Path.GetDirectoryName(full)) == "common" && full.Contains("steamapps", StringComparison.OrdinalIgnoreCase) || ProgramKind.Detect(Path.Combine(dir, main + ".exe")) != null;
    }
    static readonly EnumerationOptions All = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
    static readonly HashSet<string> PrivateDirs = new(StringComparer.OrdinalIgnoreCase) { "User Data", "UserData", "Local Storage", "Session Storage", "IndexedDB" };
    static readonly Regex PrivateFile = new(@"^(Cookies|Login Data|Web Data|Local State|History)(-journal)?$|(^|[-_])device[-_](id|state)$", RegexOptions.IgnoreCase), Token = new(@"saved_credentials|autologin\.\w+\s*=|[\w.\-]*(refresh|access|auth|session|bearer)_?token[""']?\s*[:=]\s*[""']?[A-Za-z0-9+/_=\-.]{20,}", RegexOptions.IgnoreCase), Pass = new(@"^\s*[\w.\-]*(password|passwd)\s*=\s*\S{4,}", RegexOptions.IgnoreCase | RegexOptions.Multiline);
    /// <summary>بيانات صاحب الجهاز (دخول، كوكيز، حساب) التي يحفظها البرنامج داخل مجلده. ليست جزءاً من البرنامج ولا تُنسخ أبداً.</summary>
    public static bool IsPrivate(string root, string file)
    {
        var rel = Path.GetRelativePath(root, file).Split('\\', '/'); if (rel.Length > 1 && rel[0].Equals("Users", StringComparison.OrdinalIgnoreCase) || rel[..^1].Any(PrivateDirs.Contains) || PrivateFile.IsMatch(rel[^1])) return true;
        var ext = Path.GetExtension(file).ToLowerInvariant(); if (ext is not ("" or ".json" or ".ini" or ".cfg" or ".conf" or ".config" or ".xml" or ".txt" or ".dat" or ".toml" or ".yaml" or ".yml" or ".env") || new FileInfo(file).Length > 1_000_000) return false; string t; try { t = File.ReadAllText(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
        // ملفات الترجمة فيها كلمة Password كنص للواجهة، وليست كلمة سر
        bool words = rel[..^1].Any(x => Regex.IsMatch(x, @"^(locales?|lang(uages?)?|i18n|l10n|translations?|nls)$", RegexOptions.IgnoreCase)) || Regex.IsMatch(rel[^1], @"^[a-z]{2,3}([-_][A-Za-z]{2,4})?\.\w+$");
        return Token.IsMatch(t) || !words && (ext is "" or ".ini" or ".cfg" or ".conf" or ".env") && Pass.IsMatch(t);
    }
    /// <summary>نسخة طبق الأصل من البرنامج: مجلده كاملاً، أو الملف وحده إذا كان في مجلد عام مثل «التنزيلات».</summary>
    public static int CopyOriginal(string mainFile, string dir, CancellationToken ct = default)
    {
        var src = ProgramKind.Root(mainFile); var to = Path.GetFullPath(Path.Combine(dir, "original")); Directory.CreateDirectory(to); if (src == Path.GetDirectoryName(Path.GetFullPath(mainFile)) && !IsAppFolder(src, Path.GetFileNameWithoutExtension(mainFile))) { File.Copy(mainFile, Path.Combine(to, Path.GetFileName(mainFile)), true); return 1; }
        if (Path.GetFullPath(dir).StartsWith(src + "\\", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Choose a target outside the program's own folder."); var files = Directory.EnumerateFiles(src, "*", All).Take(MaxCopyFiles + 1).ToList(); if (files.Count <= MaxCopyFiles) { var priv = files.Where(f => IsPrivate(src, f)).ToHashSet(); if (priv.Count > 0) { files.RemoveAll(priv.Contains); File.WriteAllText(Path.Combine(dir, "LEFT_OUT.md"), "# Left out on purpose\n\nThese files hold your own sign-in or account data. They are not part of the program, so they were not copied:\n\n" + string.Join("\n", priv.Select(f => "- " + (Path.GetRelativePath(src, f).Split('\\') is { Length: > 1 } r && (r[0].Equals("Users", StringComparison.OrdinalIgnoreCase) || r[..^1].Any(PrivateDirs.Contains)) ? r[0] + "\\\u2026" : Path.GetRelativePath(src, f))).Distinct()) + "\n"); } } long total = 0; foreach (var f in files) total += new FileInfo(f).Length;
        if (total > MaxCopy || files.Count > MaxCopyFiles) throw new InvalidOperationException($"This program's folder is too large to copy ({total >> 30} GB, {files.Count:N0} files)."); if (new DriveInfo(Path.GetPathRoot(to)!).AvailableFreeSpace < total + (1L << 30)) throw new InvalidOperationException($"Not enough free disk space: {(total >> 20) + 1024:N0} MB needed.");
        foreach (var f in files) { ct.ThrowIfCancellationRequested(); var t = Path.Combine(to, Path.GetRelativePath(src, f)); Directory.CreateDirectory(Path.GetDirectoryName(t)!); File.Copy(f, t, true); } return files.Count;
    }

    /// <summary>store: المجلد داخل dir الذي فيه ملفات البرنامج (original أو unpacked)، والمشاريع المسترجعة تأخذ مكتباتها وملفاتها منه.</summary>
    public static Result Recover(string mainFile, string dir, string store, CancellationToken ct = default)
    {
        var src = Path.GetDirectoryName(Path.GetFullPath(mainFile))!; using var main = Load(mainFile) ?? throw new InvalidOperationException("This file is not a .NET program."); var name = main.Name; bool Any(string rx) => main.AssemblyReferences.Any(r => Regex.IsMatch(r.Name, rx, RegexOptions.IgnoreCase)); bool web = Any(@"^Microsoft\.AspNetCore"), desk = Any(@"^(Presentation|WindowsBase|System\.Windows\.Forms)");
        var deps = Deps(Path.Combine(src, name + ".deps.json")); bool self = File.Exists(Path.Combine(src, "System.Private.CoreLib.dll")); bool IsFramework(string n, string? file) => FrameworkName(n, desk, web) && (file == null || (deps is { } d ? !d.Packages.Contains(n + ".dll") : self));
        // ملفات البرنامج نفسه (بنفس بادئة الاسم) تُسترجع كوداً؛ مكتبات الغير تبقى كما هي
        var head = name.Split('.')[0]; bool Own(string n) => n.Equals(name, StringComparison.OrdinalIgnoreCase) || head.Length >= 3 && head is not ("Microsoft" or "System") && (n.Equals(head, StringComparison.OrdinalIgnoreCase) || n.StartsWith(head + ".", StringComparison.OrdinalIgnoreCase));
        var own = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [name] = mainFile }; var libs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); var todo = new Queue<string>(new[] { mainFile }); var problems = new List<string>(); var missing = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        while (todo.Count > 0)
        {
            ct.ThrowIfCancellationRequested(); using var pe = Load(todo.Dequeue()); if (pe == null) continue;
            foreach (var r in pe.AssemblyReferences)
            {
                if (own.ContainsKey(r.Name) || libs.ContainsKey(r.Name) || r.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue; var f = new[] { ".dll", ".exe" }.Select(e => Path.Combine(src, r.Name + e)).FirstOrDefault(File.Exists);
                if (IsFramework(r.Name, f)) continue; if (f == null) { missing.Add(r.Name); continue; } (Own(r.Name) ? own : libs)[r.Name] = f; todo.Enqueue(f);
            }
        }
        if (missing.Count > 0) problems.Add("Not found next to the program (may be optional): " + string.Join(", ", missing.Take(20)));
        // الملفات التي لا تُنسخ بجانب النسخة المبنية: ما نبنيه من جديد، وملفات ‎.NET نفسها
        bool Skip(string rel)
        {
            if (rel.Contains('\\')) return false; var fn = Path.GetFileNameWithoutExtension(rel); var ext = Path.GetExtension(rel).ToLowerInvariant(); if (ext == ".pdb" || self && rel.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase)) return true; if (ext is not (".dll" or ".exe")) return rel.Equals(name + ".exe.config", StringComparison.OrdinalIgnoreCase);
            return own.ContainsKey(fn) || (deps is { } d ? d.Runtime.Contains(rel) : self && (FrameworkName(fn, desk, web) || RuntimeNative.IsMatch(fn))) || self && fn is "hostfxr" or "hostpolicy";
        }
        var skip = Directory.EnumerateFiles(src).Select(f => Path.GetFileName(f)).Where(Skip).ToList(); int side = Directory.EnumerateFiles(src, "*", All).Count() - own.Count - libs.Count;

        int screens = 0; var done = new List<string>(); var notices = new List<string>();
        foreach (var (n, f) in own)
        {
            ct.ThrowIfCancellationRequested(); using var pe = Load(f); if (pe == null) { problems.Add(n + ": cannot be read"); continue; } var d = Path.Combine(dir, n); Directory.CreateDirectory(d);
            try
            {
                var res = new UniversalAssemblyResolver(f, false, pe.DetectTargetFrameworkId(), pe.DetectRuntimePack(), PEStreamOptions.PrefetchEntireImage); var w = new Writer(own.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), libs, n.Equals(name, StringComparison.OrdinalIgnoreCase), store, skip);
                var p = new Decompiler(pe, res, w); p.DecompileProject(pe, d, ct); screens += p.Screens; Tidy(d); problems.AddRange(p.Problems.Select(x => n + ": " + x)); done.Add(n);
            }
            catch (Exception e) when (e is DecompilerException or BadImageFormatException or IOException or NotSupportedException or InvalidOperationException) { problems.Add($"{n}: {e.Message.Split('\n')[0]}"); }
            var vi = FileVersionInfo.GetVersionInfo(f); if (!string.IsNullOrWhiteSpace(vi.LegalCopyright) || !string.IsNullOrWhiteSpace(vi.CompanyName)) notices.Add($"- {Path.GetFileName(f)}: {vi.LegalCopyright} {(string.IsNullOrWhiteSpace(vi.CompanyName) ? "" : $"({vi.CompanyName})")}".TrimEnd());
        }
        Solution(dir, name, done); Rights(dir, notices, libs.Values, store); return new(done, libs.Keys.OrderBy(x => x).ToList(), screens, side, problems);
    }

    static readonly Regex Explicit = new(@"^(\s*)virtual (?=[^=({]*[\w>]\.[\w]+\s*(<[^>]*>)?\s*(\(|=>|$))", RegexOptions.Multiline | RegexOptions.Compiled);
    /// <summary>صيغ يكتبها الفاكّ ولا يقبلها المترجم، ولا تغيّر سلوك الكود.</summary>
    static void Tidy(string d)
    {
        foreach (var f in Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories)) { var t = File.ReadAllText(f); var n = Regex.Replace(t, @"^\[(module|assembly): (System\.Runtime\.CompilerServices\.)?(RefSafetyRules|NullablePublicOnly)(Attribute)?\([^)]*\)\]\r?\n", "", RegexOptions.Multiline); n = Explicit.Replace(n, "$1"); n = Regex.Replace(n, @"^(\s*)private virtual ", "$1public virtual ", RegexOptions.Multiline); n = Regex.Replace(n, @"\bcatch \(object ", "catch (System.Exception "); n = Regex.Replace(n, @"if \((obj\w*) != null\)(\s*)\{(\s*)throw;", "if ($1 != null)$2{$3System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture((System.Exception)$1).Throw();"); if (n != t) File.WriteAllText(f, n); }
    }

    static void Solution(string dir, string name, List<string> projects)
    {
        const string type = "{9A19103F-16F7-4668-BE54-9A1E7A4F7556}"; var sb = new StringBuilder("\r\nMicrosoft Visual Studio Solution File, Format Version 12.00\r\n# Visual Studio Version 17\r\n"); var ids = projects.Select(p => (p, Id: "{" + Guid.NewGuid().ToString().ToUpperInvariant() + "}")).ToList();
        foreach (var (p, id) in ids) sb.Append($"Project(\"{type}\") = \"{p}\", \"{p}\\{p}.csproj\", \"{id}\"\r\nEndProject\r\n"); sb.Append("Global\r\n\tGlobalSection(SolutionConfigurationPlatforms) = preSolution\r\n\t\tDebug|Any CPU = Debug|Any CPU\r\n\t\tRelease|Any CPU = Release|Any CPU\r\n\tEndGlobalSection\r\n\tGlobalSection(ProjectConfigurationPlatforms) = postSolution\r\n");
        foreach (var (_, id) in ids) foreach (var c in new[] { "Debug", "Release" }) sb.Append($"\t\t{id}.{c}|Any CPU.ActiveCfg = {c}|Any CPU\r\n\t\t{id}.{c}|Any CPU.Build.0 = {c}|Any CPU\r\n"); sb.Append("\tEndGlobalSection\r\nEndGlobal\r\n"); File.WriteAllText(Path.Combine(dir, name + ".sln"), sb.ToString(), new UTF8Encoding(true));
    }
    static void Rights(string dir, List<string> own, IEnumerable<string> libs, string store)
    {
        var sb = new StringBuilder("# Who owns what\n\nThis program was recovered from a finished program. Its notices were kept as they are. Recovering code does not give you the right to publish or sell it: you need to own the program, or have its licence or its owner's permission. Files with your own sign-in data were left out where DevLens recognised them, but look inside the original folder before you share it.\n\n## The program\n"); sb.Append(own.Count > 0 ? string.Join("\n", own) : "- No owner is written inside the files.").Append("\n\n## Libraries by others (kept unchanged in " + store + ")\n");
        foreach (var l in libs.OrderBy(x => x)) { var v = FileVersionInfo.GetVersionInfo(l); sb.Append($"- {Path.GetFileName(l)} {v.FileVersion}: {v.LegalCopyright}\n"); }
        var lic = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Where(f => Regex.IsMatch(Path.GetFileName(f), @"^(licen[sc]e|copying|notice|eula|third.?party)", RegexOptions.IgnoreCase)).Take(50).Select(f => "- " + Path.GetRelativePath(dir, f)).ToList(); if (lic.Count > 0) sb.Append("\n## Licence files\n" + string.Join("\n", lic) + "\n"); File.WriteAllText(Path.Combine(dir, "RIGHTS.md"), sb.ToString());
    }

    sealed class Decompiler : WholeProjectDecompiler
    {
        readonly MetadataFile _pe; readonly IAssemblyResolver _res; readonly HashSet<string> _wpf = new(StringComparer.OrdinalIgnoreCase); BamlDecompilerTypeSystem? _ts; public int Screens; public readonly List<string> Problems = new();
        static DecompilerSettings Opt() => new(LanguageVersion.CSharp12_0) { ThrowOnAssemblyResolveErrors = false, UseSdkStyleProjectFormat = true, UseNestedDirectoriesForNamespaces = false, Deconstruction = false, QueryExpressions = false };
        public Decompiler(MetadataFile pe, IAssemblyResolver res, IProjectFileWriter w) : base(Opt(), res, w, null, null)
        {
            _pe = pe; _res = res;
            foreach (var r in pe.Resources.Where(r => r.Name.EndsWith(".g.resources", StringComparison.OrdinalIgnoreCase))) { using var s = r.TryOpenStream(); if (s == null) continue; try { foreach (var e in new ResourcesFile(s)) _wpf.Add(e.Key); } catch (BadImageFormatException) { } }
        }
        protected override IEnumerable<ProjectItemInfo> WriteResourceToFile(string fileName, string resourceName, Stream entryStream)
        {
            if (!_wpf.Contains(resourceName)) return base.WriteResourceToFile(fileName, resourceName, entryStream);
            if (resourceName.EndsWith(".baml", StringComparison.OrdinalIgnoreCase))
            {
                var keep = new MemoryStream(); entryStream.CopyTo(keep); keep.Position = 0;
                try { return new[] { Xaml(fileName, keep) }; }
                catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException) { Problems.Add($"{fileName}: {e.Message.Split('\n')[0]}"); keep.Position = 0; entryStream = keep; }
            }
            var full = Path.Combine(TargetDirectory, fileName); Directory.CreateDirectory(Path.GetDirectoryName(full)!); using (var o = File.Create(full)) entryStream.CopyTo(o); return new[] { new ProjectItemInfo("Resource", fileName) };
        }
        ProjectItemInfo Xaml(string fileName, Stream s)
        {
            _ts ??= new BamlDecompilerTypeSystem(_pe, _res); var r = new XamlDecompiler(_ts, new BamlDecompilerSettings { ThrowOnAssemblyResolveErrors = false }).Decompile(s); var def = r.TypeName is { } t ? _ts.MainModule.GetTypeDefinition(t.TopLevelTypeName) : null;
            // نبقي مسار المورد الأصلي لأن الواجهات تشير إلى بعضها به
            var rel = Path.ChangeExtension(fileName, ".xaml"); if (def != null && def.Name.Equals(Path.GetFileNameWithoutExtension(rel), StringComparison.OrdinalIgnoreCase)) rel = Path.Combine(Path.GetDirectoryName(rel) ?? "", def.Name + ".xaml"); var full = Path.Combine(TargetDirectory, rel); Directory.CreateDirectory(Path.GetDirectoryName(full)!); r.Xaml.Save(full); Screens++;
            var item = new ProjectItemInfo(r.Xaml.Root?.Name.LocalName == "Application" ? "ApplicationDefinition" : "Page", rel); if (def == null) return item; var part = new PartialTypeInfo(def); foreach (var m in r.GeneratedMembers) part.AddDeclaredMember(m); foreach (var m in def.Methods.Where(m => m.Name == "_CreateDelegate" || m.Name == "Main" && m.IsStatic && item.ItemType == "ApplicationDefinition").Where(m => m.GetAttributes().Any(a => a.AttributeType.Name is "GeneratedCodeAttribute"))) part.AddDeclaredMember(m); item.PartialTypes = new() { part }; return item;
        }
    }

    sealed class Writer : IProjectFileWriter
    {
        readonly HashSet<string> _own; readonly Dictionary<string, string> _libs; readonly bool _main; readonly string _store; readonly List<string> _skip; public Writer(HashSet<string> own, Dictionary<string, string> libs, bool main, string store, List<string> skip) { _own = own; _libs = libs; _main = main; _store = store; _skip = skip; }
        static string? DeskDir() { var core = Path.GetDirectoryName(typeof(object).Assembly.Location)!; var d = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(core))!, "Microsoft.WindowsDesktop.App"); return Directory.Exists(d) ? Directory.GetDirectories(d).Select(x => Path.GetFileName(x)).OrderByDescending(x => Version.TryParse(x, out var v) ? v : new Version()).FirstOrDefault() : null; }
        static string X(string s) => SecurityElement.Escape(s) ?? "";
        public void Write(TextWriter o, IProjectInfoProvider project, IEnumerable<ProjectItemInfo> files, MetadataFile module)
        {
            var refs = module.AssemblyReferences.Select(r => r.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); bool Ref(string n) => refs.Contains(n, StringComparer.OrdinalIgnoreCase); var items = files.ToList(); bool wpf = Ref("PresentationFramework") || Ref("PresentationCore") || items.Any(i => i.ItemType is "Page" or "ApplicationDefinition"), forms = Ref("System.Windows.Forms"), web = refs.Any(r => r.StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase));
            var id = module.DetectTargetFrameworkId() ?? ""; var m = Regex.Match(id, @"Version=v?(\d+)\.(\d+)(?:\.(\d+))?"); bool old = id.StartsWith(".NETFramework"), std = id.StartsWith(".NETStandard"), core = id.StartsWith(".NETCoreApp") && int.Parse(m.Groups[1].Value) < 5; var tf = !m.Success ? "net8.0" : old ? "net" + m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value : (std ? "netstandard" : core ? "netcoreapp" : "net") + m.Groups[1].Value + "." + m.Groups[2].Value;
            if (!old && !std && !core) { var tp = module.Metadata.GetCustomAttributes(EntityHandle.AssemblyDefinition).Select(a => module.Metadata.GetCustomAttribute(a)).Where(a => a.GetAttributeType(module.Metadata).GetFullTypeName(module.Metadata).Name == "TargetPlatformAttribute").Select(a => Regex.Match(Encoding.UTF8.GetString(module.Metadata.GetBlobBytes(a.Value)), @"[Ww]indows[\d.]*").Value).FirstOrDefault(v => v != ""); if (tp != null) tf += "-" + (tp.EndsWith("7.0") ? "windows" : tp.ToLowerInvariant()); else if (wpf || forms) tf += "-windows"; }
            var h = ((PEFile)module).Reader.PEHeaders; bool exe = !h.IsDll || _main && h.CorHeader?.EntryPointTokenOrRelativeVirtualAddress > 0; var kind = !exe ? "Library" : h.PEHeader?.Subsystem == Subsystem.WindowsGui ? "WinExe" : "Exe"; var flags = h.CorHeader?.Flags ?? 0; var cpu = h.CoffHeader.Machine switch { Machine.Amd64 => "x64", Machine.Arm64 => "ARM64", _ => flags.HasFlag(CorFlags.Requires32Bit) && !flags.HasFlag(CorFlags.Prefers32Bit) ? "x86" : "AnyCPU" }; if (refs.Contains("System.Private.CoreLib")) cpu = "AnyCPU";
            o.WriteLine($"<Project Sdk=\"Microsoft.NET.Sdk{(web ? ".Web" : "")}\">\n  <PropertyGroup>\n    <OutputType>{kind}</OutputType>\n    <TargetFramework>{tf}</TargetFramework>\n    <AssemblyName>{X(module.Name)}</AssemblyName>\n    <RootNamespace />\n    <PlatformTarget>{cpu}</PlatformTarget>");
            if (wpf) o.WriteLine("    <UseWPF>true</UseWPF>"); if (forms) o.WriteLine("    <UseWindowsForms>true</UseWindowsForms>"); var ico = items.FirstOrDefault(i => i.ItemType == "ApplicationIcon"); if (File.Exists(Path.Combine(project.TargetDirectory, "app.ico"))) o.WriteLine("    <ApplicationIcon>app.ico</ApplicationIcon>"); if (File.Exists(Path.Combine(project.TargetDirectory, "app.manifest"))) o.WriteLine("    <ApplicationManifest>app.manifest</ApplicationManifest>");
            var key = module.Metadata.IsAssembly ? module.Metadata.GetBlobBytes(module.Metadata.GetAssemblyDefinition().PublicKey) : Array.Empty<byte>(); if (key.Length > 0) { File.WriteAllBytes(Path.Combine(project.TargetDirectory, "public.snk"), key); o.WriteLine("    <SignAssembly>true</SignAssembly>\n    <PublicSign>true</PublicSign>\n    <AssemblyOriginatorKeyFile>public.snk</AssemblyOriginatorKeyFile>"); }
            o.WriteLine("    <LangVersion>12.0</LangVersion>\n    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>\n    <ImplicitUsings>disable</ImplicitUsings>\n    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>\n    <EnableDefaultEmbeddedResourceItems>false</EnableDefaultEmbeddedResourceItems>\n    <EnableDefaultPageItems>false</EnableDefaultPageItems>\n    <EnableDefaultApplicationDefinition>false</EnableDefaultApplicationDefinition>\n    <TreatWarningsAsErrors>false</TreatWarningsAsErrors>\n    <WarningLevel>0</WarningLevel>\n    <NuGetAudit>false</NuGetAudit>\n    <GenerateDependencyFile>false</GenerateDependencyFile>\n    <RollForward>Major</RollForward>\n  </PropertyGroup>\n  <ItemGroup>");
            foreach (var i in items.Where(i => i.ItemType is not ("Compile" or "None" or "ApplicationIcon")).DistinctBy(i => i.ItemType + i.FileName)) { o.Write($"    <{i.ItemType} Include=\"{X(i.FileName)}\""); foreach (var (k, v) in i.AdditionalProperties ?? new()) o.Write($" {k}=\"{X(v)}\""); o.WriteLine(" />"); }
            o.WriteLine("  </ItemGroup>\n  <ItemGroup>");
            foreach (var r in refs) if (_own.Contains(r) && !r.Equals(module.Name, StringComparison.OrdinalIgnoreCase)) o.WriteLine($"    <ProjectReference Include=\"..\\{X(r)}\\{X(r)}.csproj\" />"); else if (old && !_libs.ContainsKey(r) && FrameworkName(r, true, false) && r != "mscorlib") o.WriteLine($"    <Reference Include=\"{X(r)}\" />");
            foreach (var (r, f) in _libs) o.WriteLine($"    <Reference Include=\"{X(r)}\"><HintPath>..\\{_store}\\{X(Path.GetFileName(f))}</HintPath>{(Ref(r) ? "" : "<Aliases>indirect</Aliases>")}</Reference>"); // غير المباشرة باسم مستعار: تلزم للترجمة ولا تتعارض أسماؤها
            // مشروع بلا واجهة يستخدم مكتبة تأتي مع ‎.NET لسطح المكتب (مثل ProtectedData)
            if (!old && !wpf && !forms) foreach (var r in refs.Where(r => !Fx.Value.Core.Contains(r) && Fx.Value.Desk.Contains(r) && !_libs.ContainsKey(r) && !_own.Contains(r))) if (DeskDir() is { } dd) o.WriteLine($"    <Reference Include=\"{X(r)}\"><HintPath>$(NetCoreTargetingPackRoot)\\..\\shared\\Microsoft.WindowsDesktop.App\\{dd}\\{X(r)}.dll</HintPath><Private>false</Private></Reference>");
            if (old) o.WriteLine("    <PackageReference Include=\"Microsoft.NETFramework.ReferenceAssemblies\" Version=\"1.0.3\" PrivateAssets=\"all\" />"); o.WriteLine("  </ItemGroup>");
            if (_main) { o.WriteLine($"  <ItemGroup>\n    <None Include=\"..\\{_store}\\**\\*\" Exclude=\"{string.Join(";", _skip.Select(f => $"..\\{_store}\\{X(f)}"))}\" Link=\"%(RecursiveDir)%(Filename)%(Extension)\" CopyToOutputDirectory=\"PreserveNewest\" />"); if (_store != "original") o.WriteLine("    <None Include=\"..\\original\\**\\*\" Exclude=\"..\\original\\*.exe\" Link=\"%(RecursiveDir)%(Filename)%(Extension)\" CopyToOutputDirectory=\"PreserveNewest\" />"); o.WriteLine("  </ItemGroup>"); }
            o.WriteLine("</Project>");
        }
    }
}
