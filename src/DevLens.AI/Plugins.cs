using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DevLens.Core;
using DevLens.Database;
using Microsoft.EntityFrameworkCore;

namespace DevLens.AI;

/// <summary>manifest.json داخل .zplugin (حزمة ZIP). الإضافات تصريحية فقط: لا يُنفَّذ أي كود منها (sandbox بالتصميم).</summary>
public class PluginManifest
{
    public string Id { get; set; } = ""; public string Name { get; set; } = ""; public string Version { get; set; } = "1.0.0";
    public string Author { get; set; } = ""; public string Description { get; set; } = ""; public string Kind { get; set; } = "ai-provider";
    public string MinHostVersion { get; set; } = "1.0.0";
    public List<string> Permissions { get; set; } = new();
    public ProviderSpec? Provider { get; set; }
}
public class ProviderSpec
{
    public string Type { get; set; } = "";          // ollama | openai-compatible | anthropic
    public string BaseUrl { get; set; } = "";
    public string DefaultModel { get; set; } = "";
    public string Auth { get; set; } = "none";      // none | apikey (متقدّم/اختياري)
    public string? SignInNote { get; set; }
    public string Command { get; set; } = "";       // type=cli فقط
    public List<string> Args { get; set; } = new();
}
public record PluginPackage(PluginManifest Manifest, string SignatureStatus, string? Publisher, string Fingerprint, string Error = "");

public static class Zplugin
{
    public const string HostVersion = "1.0.0";
    static readonly Regex IdRx = new(@"^[a-z0-9][a-z0-9.\-]{2,60}$");
    static readonly string[] AllowedTypes = { "ollama", "openai-compatible", "anthropic", "gemini", "cli" };
    static readonly HashSet<string> CliAllowed = new(StringComparer.OrdinalIgnoreCase) { "claude", "gemini", "codex", "llm" };
    static readonly JsonSerializerOptions Opt = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };

    /// <summary>يفحص الحزمة دون تثبيتها: بنية، manifest، صلاحيات، توقيع.</summary>
    public static PluginPackage Inspect(string file, ISet<string>? trustedFingerprints = null)
    {
        try
        {
            using var z = ZipFile.OpenRead(file);
            if (z.Entries.Count > 200 || z.Entries.Sum(e => e.Length) > 5_000_000) return Bad("The package is suspiciously large.");
            foreach (var e in z.Entries) if (e.FullName.Contains("..") || Path.IsPathRooted(e.FullName)) return Bad("Suspicious path inside the package: " + e.FullName);
            var me = z.GetEntry("manifest.json"); if (me == null) return Bad("manifest.json is missing.");
            PluginManifest m; using (var s = me.Open()) m = JsonSerializer.Deserialize<PluginManifest>(s, Opt) ?? throw new JsonException("empty manifest");
            if (!IdRx.IsMatch(m.Id)) return Bad("Invalid plugin id (a-z 0-9 . -).");
            if (string.IsNullOrWhiteSpace(m.Name) || !Version.TryParse(m.Version, out _)) return Bad("Invalid name or version.");
            if (Version.TryParse(m.MinHostVersion, out var mv) && mv > Version.Parse(HostVersion)) return Bad($"Requires DevLens {m.MinHostVersion} or newer.");
            if (m.Kind != "ai-provider" || m.Provider == null || !AllowedTypes.Contains(m.Provider.Type)) return Bad("Unsupported provider type. Supported: " + string.Join(", ", AllowedTypes));
            var ps = m.Provider;
            if (ps.Type == "cli")
            {
                if (!CliAllowed.Contains(ps.Command)) return Bad("Only these AI command-line tools are allowed: " + string.Join(", ", CliAllowed));
                if (ps.Args.Any(x => x.Contains("dangerously", StringComparison.OrdinalIgnoreCase) || x.Contains("yolo", StringComparison.OrdinalIgnoreCase))) return Bad("Arguments that disable safety checks are not allowed.");
                if (ps.Args.Any(x => !Regex.IsMatch(x, @"^[\w\-.=:/]{1,60}$"))) return Bad("Unsafe argument (allowed: letters, digits, - . = : /).");
                if (!m.Permissions.Contains("exec:" + ps.Command)) return Bad($"The plugin did not declare the exec:{ps.Command} permission.");
            }
            else
            {
                if (!Uri.TryCreate(ps.BaseUrl, UriKind.Absolute, out var u) || (u.Scheme != "https" && !(u.Scheme == "http" && u.IsLoopback))) return Bad("BaseUrl must be https, or http on localhost only.");
                var host = u.Host; if (!m.Permissions.Contains("network:" + host) && !m.Permissions.Contains("network:*")) return Bad($"The plugin did not declare the network:{host} permission.");
            }
            var (status, pub, fp) = Verify(z, trustedFingerprints);
            if (status == "invalid") return new(m, status, pub, fp, "Invalid signature — the package was modified after signing.");
            return new(m, status, pub, fp);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException) { return Bad("Corrupted package: " + ex.Message); }
        static PluginPackage Bad(string e) => new(new PluginManifest(), "invalid", null, "", e);
    }

    static string ContentHash(ZipArchive z)
    {
        using var sha = SHA256.Create(); var sb = new StringBuilder();
        foreach (var e in z.Entries.Where(e => e.FullName != "signature.json" && !e.FullName.EndsWith('/')).OrderBy(e => e.FullName, StringComparer.Ordinal))
        { using var s = e.Open(); sb.Append(e.FullName).Append(':').Append(Convert.ToHexString(SHA256.HashData(s))).Append('\n'); }
        return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    static (string, string?, string) Verify(ZipArchive z, ISet<string>? trusted)
    {
        var se = z.GetEntry("signature.json"); if (se == null) return ("unsigned", null, "");
        try
        {
            using var s = se.Open(); var d = JsonDocument.Parse(s).RootElement;
            var pub = d.GetProperty("publisher").GetString(); var pk = Convert.FromBase64String(d.GetProperty("publicKey").GetString()!); var sig = Convert.FromBase64String(d.GetProperty("signature").GetString()!);
            var fp = Convert.ToHexString(SHA256.HashData(pk))[..16];
            using var rsa = RSA.Create(); rsa.ImportRSAPublicKey(pk, out _);
            var ok = rsa.VerifyData(Encoding.UTF8.GetBytes(ContentHash(z)), sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return (!ok ? "invalid" : trusted?.Contains(fp) == true ? "signed-trusted" : "signed-untrusted", pub, fp);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException or CryptographicException) { return ("invalid", null, ""); }
    }

    /// <summary>أداة للمطوّرين: توقّع مجلد إضافة وتنتج .zplugin (يُرجع بصمة المفتاح العام).</summary>
    public static string Pack(string srcDir, string outFile, string publisher, RSA key)
    {
        if (File.Exists(outFile)) File.Delete(outFile);
        using (var z = ZipFile.Open(outFile, ZipArchiveMode.Create))
            foreach (var f in Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories)) z.CreateEntryFromFile(f, Path.GetRelativePath(srcDir, f).Replace('\\', '/'));
        using (var z = ZipFile.Open(outFile, ZipArchiveMode.Update))
        {
            var pk = key.ExportRSAPublicKey(); var sig = key.SignData(Encoding.UTF8.GetBytes(ContentHash(z)), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var e = z.CreateEntry("signature.json"); using var w = new StreamWriter(e.Open());
            w.Write(JsonSerializer.Serialize(new { publisher, publicKey = Convert.ToBase64String(pk), signature = Convert.ToBase64String(sig) }));
            return Convert.ToHexString(SHA256.HashData(pk))[..16];
        }
    }
}

public sealed class PluginManager
{
    readonly IDbFactory _f; readonly string _dir; readonly string _trustFile;
    public PluginManager(IDbFactory f, string dataDir) { _f = f; _dir = Path.Combine(dataDir, "plugins"); _trustFile = Path.Combine(dataDir, "trusted-publishers.txt"); Directory.CreateDirectory(_dir); }

    public HashSet<string> Trusted() => File.Exists(_trustFile) ? File.ReadAllLines(_trustFile).Where(l => l.Trim() != "").ToHashSet() : new();
    public void Trust(string fp) { var t = Trusted(); t.Add(fp); File.WriteAllLines(_trustFile, t); }
    public PluginPackage Inspect(string file) => Zplugin.Inspect(file, Trusted());

    /// <summary>التثبيت يتم بعد موافقة المستخدم على الصلاحيات في الواجهة.</summary>
    public async Task<PluginRecord> InstallAsync(string file, bool allowUnsigned)
    {
        var pkg = Inspect(file); if (pkg.Error != "") throw new InvalidOperationException(pkg.Error);
        if (pkg.SignatureStatus == "unsigned" && !allowUnsigned) throw new InvalidOperationException("The plugin is unsigned and you did not confirm allowing it.");
        var dest = Path.Combine(_dir, pkg.Manifest.Id);
        if (Directory.Exists(dest))
        {
            var old = Load(new PluginRecord { InstallPath = dest });
            if (old?.Provider?.BaseUrl != pkg.Manifest.Provider!.BaseUrl) KeyStore.Delete(Path.GetDirectoryName(_dir)!, pkg.Manifest.Id);
            Directory.Delete(dest, true);
        }
        ZipFile.ExtractToDirectory(file, dest);
        await using var db = _f.Create();
        var rec = await db.Plugins.FirstOrDefaultAsync(p => p.PluginId == pkg.Manifest.Id) ?? new PluginRecord { PluginId = pkg.Manifest.Id };
        rec.Name = pkg.Manifest.Name; rec.Version = pkg.Manifest.Version; rec.Author = pkg.Publisher ?? pkg.Manifest.Author; rec.Kind = pkg.Manifest.Kind; rec.InstallPath = dest;
        rec.PermissionsJson = JsonSerializer.Serialize(pkg.Manifest.Permissions); rec.SignatureStatus = pkg.SignatureStatus; rec.Enabled = true;
        if (rec.Id == 0) db.Plugins.Add(rec); await db.SaveChangesAsync();
        db.Operations.Add(new OperationLog { Kind = "plugin", Title = $"Installed {rec.Name} {rec.Version}", Status = "applied", DetailJson = JsonSerializer.Serialize(new { rec.SignatureStatus, pkg.Manifest.Permissions }) }); await db.SaveChangesAsync();
        return rec;
    }
    /// <summary>ينشئ إضافة مزوّد من نموذج في الواجهة (غير موقّعة) ويثبّتها.</summary>
    public async Task<PluginRecord> CreateAsync(PluginManifest m)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "dl_plug_" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(tmp);
        try
        {
            File.WriteAllText(Path.Combine(tmp, "manifest.json"), JsonSerializer.Serialize(m, new JsonSerializerOptions { WriteIndented = true }));
            var z = tmp + ".zplugin"; ZipFile.CreateFromDirectory(tmp, z);
            try { return await InstallAsync(z, true); } finally { File.Delete(z); }
        }
        finally { Directory.Delete(tmp, true); }
    }
    public async Task<List<PluginRecord>> ListAsync() { await using var db = _f.Create(); return await db.Plugins.AsNoTracking().OrderBy(p => p.Name).ToListAsync(); }
    public async Task SetEnabledAsync(long id, bool on) { await using var db = _f.Create(); var p = await db.Plugins.FindAsync(id); if (p != null) { p.Enabled = on; await db.SaveChangesAsync(); } }
    public async Task UninstallAsync(long id)
    {
        await using var db = _f.Create(); var p = await db.Plugins.FindAsync(id); if (p == null) return;
        if (Directory.Exists(p.InstallPath) && Path.GetFullPath(p.InstallPath).StartsWith(Path.GetFullPath(_dir), StringComparison.OrdinalIgnoreCase)) Directory.Delete(p.InstallPath, true);
        KeyStore.Delete(Path.GetDirectoryName(_dir)!, p.PluginId);
        db.Plugins.Remove(p); await db.SaveChangesAsync();
    }
    public PluginManifest? Load(PluginRecord r) { try { return JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(Path.Combine(r.InstallPath, "manifest.json")), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }); } catch { return null; } }
}

/// <summary>مفاتيح API الاختيارية تُحفظ مشفّرة بـ DPAPI (مرتبطة بحساب ويندوز الحالي).</summary>
public static class KeyStore
{
    static string P(string dir, string id) => Path.Combine(dir, "keys", id + ".bin");
    public static void Save(string dir, string id, string key) { Directory.CreateDirectory(Path.Combine(dir, "keys")); File.WriteAllBytes(P(dir, id), ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser)); }
    public static string? Load(string dir, string id) { try { var f = P(dir, id); return File.Exists(f) ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(f), null, DataProtectionScope.CurrentUser)) : null; } catch (CryptographicException) { return null; } }
    public static void Delete(string dir, string id) { var f = P(dir, id); if (File.Exists(f)) File.Delete(f); }
}
