using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;

namespace DevLens.ReverseEngineering;

public record Finding(string Level, string Text); // Confirmed | Strong indication | Hypothesis | Unknown
public record SectionInfo(string Name, uint VirtualSize, int RawSize, string Flags, double Entropy);
public record ImportInfo(string Dll, string[] Functions);

public class BinaryReport
{
    public string Path = "", Format = "Unknown"; public long Size; public string Sha256 = "";
    public string Architecture = "", Subsystem = "", Kind = "", Timestamp = "", EntryPoint = "", ImageBase = "", LinkerVersion = "";
    public List<SectionInfo> Sections = new(); public List<ImportInfo> Imports = new(); public List<string> Exports = new();
    public List<string> Strings = new(), Resources = new(), Security = new(), DebugInfo = new(), DotNet = new(), VersionInfo = new();
    public List<Finding> Findings = new();
    public string? Error;
    public string Render()
    {
        var s = new StringBuilder();
        s.AppendLine($"File: {Path}\nSize: {Size:N0}  SHA-256: {Sha256}\nFormat: {Format}  Arch: {Architecture}  Kind: {Kind}  Subsystem: {Subsystem}");
        if (Error != null) s.AppendLine("ERROR: " + Error);
        if (EntryPoint != "") s.AppendLine($"Entry point: {EntryPoint}  ImageBase: {ImageBase}  Linker: {LinkerVersion}  Compiled(timestamp): {Timestamp}");
        if (VersionInfo.Count > 0) { s.AppendLine("\nVersion info:"); VersionInfo.ForEach(v => s.AppendLine("  " + v)); }
        if (Security.Count > 0) { s.AppendLine("\nSecurity:"); Security.ForEach(v => s.AppendLine("  " + v)); }
        if (DotNet.Count > 0) { s.AppendLine("\n.NET metadata:"); DotNet.ForEach(v => s.AppendLine("  " + v)); }
        if (DebugInfo.Count > 0) { s.AppendLine("\nDebug:"); DebugInfo.ForEach(v => s.AppendLine("  " + v)); }
        s.AppendLine("\nSections:"); foreach (var x in Sections) s.AppendLine($"  {x.Name,-10} vsize={x.VirtualSize,-9} raw={x.RawSize,-9} {x.Flags,-5} entropy={x.Entropy:F2}");
        if (Imports.Count > 0) { s.AppendLine($"\nImports ({Imports.Count} DLLs):"); foreach (var i in Imports) s.AppendLine($"  {i.Dll}: {string.Join(", ", i.Functions.Take(12))}{(i.Functions.Length > 12 ? $" … (+{i.Functions.Length - 12})" : "")}"); }
        if (Exports.Count > 0) s.AppendLine($"\nExports ({Exports.Count}): " + string.Join(", ", Exports.Take(30)));
        if (Resources.Count > 0) s.AppendLine("\nResources: " + string.Join(", ", Resources));
        s.AppendLine("\nFindings:"); foreach (var f in Findings) s.AppendLine($"  [{f.Level}] {f.Text}");
        s.AppendLine($"\nInteresting strings ({Strings.Count}):"); foreach (var x in Strings.Take(60)) s.AppendLine("  " + x);
        return s.ToString();
    }
}

public static class PeAnalyzer
{
    static readonly Dictionary<string, string> ApiHints = new(StringComparer.OrdinalIgnoreCase)
    {
        ["WriteProcessMemory"] = "can write into another process's memory (possible injection technique)", ["CreateRemoteThread"] = "can create a thread in another process",
        ["VirtualAllocEx"] = "allocates memory in another process", ["IsDebuggerPresent"] = "checks for a debugger (possible anti-debug)", ["CheckRemoteDebuggerPresent"] = "debugger check",
        ["InternetOpenA"] = "network access via WinINet", ["InternetOpenW"] = "network access via WinINet", ["WSAStartup"] = "uses Winsock (networking)", ["URLDownloadToFileW"] = "downloads files from the network",
        ["URLDownloadToFileA"] = "downloads files from the network", ["WinHttpOpen"] = "HTTP access via WinHTTP", ["RegSetValueExW"] = "modifies the registry", ["RegSetValueExA"] = "modifies the registry", ["RegCreateKeyExW"] = "creates registry keys",
        ["CreateServiceW"] = "creates a Windows service", ["CryptEncrypt"] = "encryption via CryptoAPI", ["BCryptEncrypt"] = "encryption via CNG", ["ShellExecuteW"] = "launches programs/links", ["ShellExecuteA"] = "launches programs/links",
        ["CreateProcessW"] = "creates processes", ["CreateProcessA"] = "creates processes", ["LoadLibraryA"] = "loads DLLs dynamically", ["LoadLibraryW"] = "loads DLLs dynamically", ["GetProcAddress"] = "resolves functions dynamically",
        ["CreateFileW"] = "file operations", ["SetWindowsHookExW"] = "installs hooks (could be keylogging or UI tooling)", ["GetAsyncKeyState"] = "reads keyboard state",
    };
    static readonly string[] PackerSections = { "UPX0", "UPX1", ".aspack", ".adata", ".themida", ".vmp0", ".vmp1", ".petite", ".nsp0", ".MPRESS1", ".enigma1" };

    public static BinaryReport Analyze(string path)
    {
        var r = new BinaryReport { Path = path };
        try
        {
            var fi = new FileInfo(path); r.Size = fi.Length;
            if (fi.Length > 1L << 30) { r.Error = "File is larger than 1 GB."; return r; }
            var bytes = File.ReadAllBytes(path);
            r.Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            if (bytes.Length > 4 && bytes[0] == 0x7F && bytes[1] == 'E' && bytes[2] == 'L' && bytes[3] == 'F') return Elf(r, bytes);
            if (bytes.Length > 4 && (BitConverter.ToUInt32(bytes, 0) is 0xFEEDFACE or 0xFEEDFACF or 0xCEFAEDFE or 0xCFFAEDFE)) { r.Format = "Mach-O"; r.Findings.Add(new("Confirmed", "Mach-O file: detailed analysis is not supported yet (header only).")); return r; }
            if (bytes.Length < 64 || bytes[0] != 'M' || bytes[1] != 'Z') { r.Error = "Not a recognised PE/ELF/Mach-O file (may be corrupted or an unsupported format)."; return r; }
            using var pe = new PEReader(new MemoryStream(bytes));
            var h = pe.PEHeaders; if (h.PEHeader == null) { r.Error = "Incomplete PE header."; return r; }
            r.Format = h.PEHeader.Magic == PEMagic.PE32Plus ? "PE32+" : "PE32";
            r.Architecture = h.CoffHeader.Machine.ToString(); r.Subsystem = h.PEHeader.Subsystem.ToString();
            r.Kind = h.CoffHeader.Characteristics.HasFlag(Characteristics.Dll) ? "DLL" : h.PEHeader.Subsystem == Subsystem.Native ? "Driver (SYS)" : "EXE";
            if (path.EndsWith(".sys", StringComparison.OrdinalIgnoreCase)) r.Kind = "Driver (SYS)";
            r.Timestamp = DateTimeOffset.FromUnixTimeSeconds((uint)h.CoffHeader.TimeDateStamp).ToString("u") + (h.CoffHeader.TimeDateStamp < 0 || DateTimeOffset.FromUnixTimeSeconds((uint)h.CoffHeader.TimeDateStamp) > DateTimeOffset.UtcNow.AddDays(1) ? " (not a real date — deterministic/reproducible build)" : "");
            r.EntryPoint = "0x" + h.PEHeader.AddressOfEntryPoint.ToString("X"); r.ImageBase = "0x" + h.PEHeader.ImageBase.ToString("X");
            r.LinkerVersion = $"{h.PEHeader.MajorLinkerVersion}.{h.PEHeader.MinorLinkerVersion}";
            var dc = h.PEHeader.DllCharacteristics;
            r.Security.Add($"ASLR: {dc.HasFlag(DllCharacteristics.DynamicBase)}   DEP/NX: {dc.HasFlag(DllCharacteristics.NxCompatible)}   CFG: {dc.HasFlag(DllCharacteristics.ControlFlowGuard)}   HighEntropyVA: {dc.HasFlag(DllCharacteristics.HighEntropyVirtualAddressSpace)}");
            if (h.PEHeader.CertificateTableDirectory.Size > 0) r.Security.Add("Contains an Authenticode signature (its validity / trust chain is NOT verified here).");

            foreach (var s in h.SectionHeaders)
            {
                var raw = s.SizeOfRawData > 0 && s.PointerToRawData + s.SizeOfRawData <= bytes.Length ? bytes.AsSpan(s.PointerToRawData, s.SizeOfRawData) : default;
                var fl = (s.SectionCharacteristics.HasFlag(SectionCharacteristics.MemRead) ? "R" : "") + (s.SectionCharacteristics.HasFlag(SectionCharacteristics.MemWrite) ? "W" : "") + (s.SectionCharacteristics.HasFlag(SectionCharacteristics.MemExecute) ? "X" : "");
                r.Sections.Add(new(s.Name, (uint)s.VirtualSize, s.SizeOfRawData, fl, Entropy(raw)));
            }
            ReadImports(bytes, h, r); ReadExports(bytes, h, r);
            if (h.PEHeader.ResourceTableDirectory.Size > 0) r.Resources.Add($"resource table, {h.PEHeader.ResourceTableDirectory.Size:N0} bytes");
            try { foreach (var d in pe.ReadDebugDirectory()) { r.DebugInfo.Add(d.Type.ToString()); if (d.Type == DebugDirectoryEntryType.CodeView) r.DebugInfo.Add("PDB: " + pe.ReadCodeViewDebugDirectoryData(d).Path); } } catch { }
            try { var vi = FileVersionInfo.GetVersionInfo(path); foreach (var (k, v) in new[] { ("Company", vi.CompanyName), ("Product", vi.ProductName), ("Description", vi.FileDescription), ("FileVersion", vi.FileVersion), ("Original name", vi.OriginalFilename), ("Copyright", vi.LegalCopyright) }) if (!string.IsNullOrWhiteSpace(v)) r.VersionInfo.Add($"{k}: {v}"); } catch { }
            if (h.CorHeader != null) ReadDotNet(pe, h, r);
            r.Strings = ExtractStrings(bytes);
            Findings(r, h);
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException or IOException or ArgumentException or UnauthorizedAccessException) { r.Error = "Could not analyse the file: " + ex.Message; }
        return r;
    }

    static BinaryReport Elf(BinaryReport r, byte[] b)
    {
        r.Format = b[4] == 2 ? "ELF64" : "ELF32"; var m = BitConverter.ToUInt16(b, 18);
        r.Architecture = m switch { 0x3E => "x86-64", 0x03 => "x86", 0xB7 => "ARM64", 0x28 => "ARM", _ => "0x" + m.ToString("X") };
        r.Kind = BitConverter.ToUInt16(b, 16) switch { 2 => "Executable", 3 => "Shared object/PIE", 1 => "Relocatable", _ => "Other" };
        r.Strings = ExtractStrings(b); r.Findings.Add(new("Confirmed", "ELF file. Functions, imports and calls are available for x86/x64.")); return r;
    }

    static int Rva(PEHeaders h, int rva) { foreach (var s in h.SectionHeaders) if (rva >= s.VirtualAddress && rva < s.VirtualAddress + Math.Max(s.VirtualSize, s.SizeOfRawData)) return rva - s.VirtualAddress + s.PointerToRawData; return -1; }
    static string CStr(byte[] b, int off) { if (off < 0 || off >= b.Length) return ""; int e = off; while (e < b.Length && b[e] != 0 && e - off < 300) e++; return Encoding.ASCII.GetString(b, off, e - off); }

    static void ReadImports(byte[] b, PEHeaders h, BinaryReport r)
    {
        var dd = h.PEHeader!.ImportTableDirectory; if (dd.Size == 0) return; int off = Rva(h, dd.RelativeVirtualAddress); if (off < 0) return;
        bool is64 = h.PEHeader.Magic == PEMagic.PE32Plus;
        for (int i = 0; i < 512 && off + 20 <= b.Length; i++, off += 20)
        {
            int ilt = BitConverter.ToInt32(b, off), nameRva = BitConverter.ToInt32(b, off + 12), iat = BitConverter.ToInt32(b, off + 16);
            if (nameRva == 0) break; var dll = CStr(b, Rva(h, nameRva)); var funcs = new List<string>();
            int t = Rva(h, ilt != 0 ? ilt : iat); if (t < 0) { r.Imports.Add(new(dll, Array.Empty<string>())); continue; }
            for (int k = 0; k < 4000; k++)
            {
                int p = t + k * (is64 ? 8 : 4); if (p + 8 > b.Length) break;
                ulong v = is64 ? BitConverter.ToUInt64(b, p) : BitConverter.ToUInt32(b, p); if (v == 0) break;
                if ((is64 ? v >> 63 : v >> 31) == 1) funcs.Add("#" + (v & 0xFFFF)); else funcs.Add(CStr(b, Rva(h, (int)(v & 0x7FFFFFFF)) + 2));
            }
            r.Imports.Add(new(dll, funcs.ToArray()));
        }
    }
    static void ReadExports(byte[] b, PEHeaders h, BinaryReport r)
    {
        var dd = h.PEHeader!.ExportTableDirectory; if (dd.Size == 0) return; int off = Rva(h, dd.RelativeVirtualAddress); if (off < 0 || off + 40 > b.Length) return;
        int n = BitConverter.ToInt32(b, off + 24), names = Rva(h, BitConverter.ToInt32(b, off + 32)); if (names < 0) return;
        for (int i = 0; i < Math.Min(n, 2000); i++) { int p = names + i * 4; if (p + 4 > b.Length) break; r.Exports.Add(CStr(b, Rva(h, BitConverter.ToInt32(b, p)))); }
    }
    static void ReadDotNet(PEReader pe, PEHeaders h, BinaryReport r)
    {
        try
        {
            var md = pe.GetMetadataReader(); var a = md.GetAssemblyDefinition();
            r.DotNet.Add($"Assembly: {md.GetString(a.Name)} {a.Version}   Runtime metadata: {md.MetadataVersion}");
            r.DotNet.Add($"Types: {md.TypeDefinitions.Count}  Methods: {md.MethodDefinitions.Count}  Entry token: 0x{h.CorHeader!.EntryPointTokenOrRelativeVirtualAddress:X}");
            r.DotNet.Add("References: " + string.Join(", ", md.AssemblyReferences.Select(x => md.GetString(md.GetAssemblyReference(x).Name)).Take(25)));
            var types = md.TypeDefinitions.Select(t => md.GetTypeDefinition(t)).Where(t => md.GetString(t.Name) != "<Module>").Select(t => (md.GetString(t.Namespace) + "." + md.GetString(t.Name)).TrimStart('.')).Take(25);
            r.DotNet.Add("Sample types: " + string.Join(", ", types));
            if (h.CorHeader.Flags.HasFlag(CorFlags.ILOnly)) r.DotNet.Add("IL-only (can be decompiled with tools such as dnSpyEx/ILSpy).");
        }
        catch (BadImageFormatException) { r.DotNet.Add("Could not read .NET metadata (may be obfuscated)."); }
    }

    static void Findings(BinaryReport r, PEHeaders h)
    {
        var f = r.Findings;
        f.Add(new("Confirmed", $"{r.Format} {r.Kind} for {r.Architecture}; {r.Sections.Count} sections; {r.Imports.Sum(i => i.Functions.Length)} imported functions from {r.Imports.Count} DLLs."));
        if (h.CorHeader != null) f.Add(new("Confirmed", "Managed .NET application (CLR header present)."));
        var all = r.Imports.SelectMany(i => i.Functions).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (api, why) in ApiHints) if (all.Contains(api)) f.Add(new("Strong indication", $"Imports {api}: {why}. (An import does not prove actual use.)"));
        var pack = r.Sections.Where(s => PackerSections.Contains(s.Name, StringComparer.OrdinalIgnoreCase)).Select(s => s.Name).ToList();
        if (pack.Count > 0) f.Add(new("Strong indication", "Section names known from packers/protectors: " + string.Join(", ", pack)));
        var hi = r.Sections.Where(s => s.Entropy > 7.2 && s.RawSize > 4096).Select(s => s.Name).ToList();
        if (hi.Count > 0) f.Add(new("Hypothesis", "High entropy (>7.2) in: " + string.Join(", ", hi) + " — may mean packing/encryption, or just compressed resources."));
        if (h.CorHeader == null && r.Imports.Sum(i => i.Functions.Length) is > 0 and < 8) f.Add(new("Hypothesis", "Very few imports — common in packed files (not conclusive)."));
        if (r.Sections.Any(s => s.Flags.Contains('W') && s.Flags.Contains('X'))) f.Add(new("Strong indication", "A section is both writable and executable (W+X)."));
        var epRva = h.PEHeader!.AddressOfEntryPoint; var epSec = h.SectionHeaders.FirstOrDefault(s => epRva >= s.VirtualAddress && epRva < s.VirtualAddress + s.VirtualSize);
        if (epSec.Name != null && h.SectionHeaders.Length > 1 && epSec.Name == h.SectionHeaders[^1].Name && h.CorHeader == null) f.Add(new("Hypothesis", $"Entry point is in the last section ({epSec.Name}) — a common packer pattern."));
        var dlls = r.Imports.Select(i => i.Dll.ToLowerInvariant()).ToList();
        if (dlls.Any(d => d.StartsWith("vcruntime") || d.StartsWith("msvcp") || d.StartsWith("msvcr"))) f.Add(new("Strong indication", "Probably built with MSVC (imports VC runtime libraries)."));
        if (r.Strings.Any(s => s.Contains("Go build ID") || s.Contains("runtime.main"))) f.Add(new("Strong indication", "Strings indicate the Go runtime."));
        if (r.Strings.Any(s => s.Contains("rust_panic") || s.Contains("/rustc/"))) f.Add(new("Strong indication", "Strings indicate Rust."));
        if (r.Strings.Any(s => s.Contains("python3", StringComparison.OrdinalIgnoreCase))) f.Add(new("Hypothesis", "References to Python (may be bundled with PyInstaller or load an interpreter)."));
        f.Add(new("Unknown", "Actual runtime behaviour is unknown: the file was not executed (dynamic analysis is intentionally off)."));
    }

    static double Entropy(ReadOnlySpan<byte> d)
    {
        if (d.Length == 0) return 0; Span<int> c = stackalloc int[256]; foreach (var x in d) c[x]++;
        double e = 0; foreach (var n in c) if (n > 0) { var p = (double)n / d.Length; e -= p * Math.Log2(p); } return e;
    }

    static readonly Regex Interesting = new(@"https?://|\.dll|\.exe|\\|HKEY_|password|token|cmd\.exe|powershell|\.pdb|\.\w{2,4}$|[A-Za-z]:\\", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    public static bool IsInteresting(string s) => Interesting.IsMatch(s);
    public static List<string> ExtractStrings(byte[] b, int min = 6) => AllStrings(b, min).Where(s => Interesting.IsMatch(s)).OrderByDescending(s => s.Length).Take(300).ToList();
    /// <summary>كل النصوص (ASCII وUTF-16) بترتيب ظهورها.</summary>
    public static List<string> AllStrings(byte[] b, int min = 5, int max = 300_000)
    {
        var seen = new HashSet<string>(); var all = new List<string>(); int st = -1;
        void Put(string s) { if (all.Count < max && seen.Add(s)) all.Add(s); }
        for (int i = 0; i <= b.Length; i++) { bool ok = i < b.Length && b[i] is >= 32 and < 127; if (ok && st < 0) st = i; else if (st >= 0 && (!ok || i - st >= 400)) { if (i - st >= min) Put(Encoding.ASCII.GetString(b, st, i - st)); st = ok ? i : -1; } }
        for (int i = 0; i + 1 < b.Length;) { int s = i; while (i + 1 < b.Length && b[i] is >= 32 and < 127 && b[i + 1] == 0 && i - s < 800) i += 2; if (i - s >= min * 2) Put(Encoding.Unicode.GetString(b, s, i - s)); i = i == s ? i + 1 : i; }
        return all;
    }
}

public record ExternalTool(string Name, string Path, string Purpose);
public static class ExternalTools
{
    static readonly (string Name, string[] Exes, string Purpose)[] Known =
    {
        ("Ghidra", new[] { "ghidraRun.bat" }, "Decompiler / disassembler"), ("Detect It Easy", new[] { "die.exe", "diec.exe" }, "Packer/compiler detection"),
        ("PE-bear", new[] { "PE-bear.exe" }, "PE viewer"), ("dnSpyEx", new[] { "dnSpy.exe", "dnSpyEx.exe" }, ".NET decompiler/debugger"), ("x64dbg", new[] { "x64dbg.exe", "x32dbg.exe" }, "Debugger"),
    };
    public static List<ExternalTool> Detect()
    {
        var roots = new List<string> { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"C:\Tools", @"C:\" };
        roots.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'));
        var res = new List<ExternalTool>();
        foreach (var (name, exes, purpose) in Known)
        {
            string? hit = null;
            foreach (var r in roots.Where(Directory.Exists).Distinct())
            {
                foreach (var e in exes) { try { var p = System.IO.Path.Combine(r, e); if (File.Exists(p)) { hit = p; break; } hit = Directory.EnumerateDirectories(r, "*" + name.Split(' ')[0] + "*", SearchOption.TopDirectoryOnly).SelectMany(d => { try { return Directory.EnumerateFiles(d, e, SearchOption.AllDirectories).Take(1); } catch { return Array.Empty<string>(); } }).FirstOrDefault(); if (hit != null) break; } catch { } }
                if (hit != null) break;
            }
            res.Add(new(name, hit ?? "", purpose));
        }
        return res;
    }
    public static void Launch(ExternalTool t, string? file) { if (t.Path == "") return; Process.Start(new ProcessStartInfo(t.Path, file != null ? $"\"{file}\"" : "") { UseShellExecute = true, WorkingDirectory = System.IO.Path.GetDirectoryName(t.Path)! }); }
}
