using System.Text;

namespace DevLens.ReverseEngineering;

/// <summary>يتعرّف على نوع البرنامج أو محرك اللعبة من ملفاته، وأين كوده الفعلي، وما الذي يُسترجع منه.</summary>
public sealed record ProgramKind(string Name, string Note, string? Core = null, string? ManagedMain = null, string? Pack = null)
{
    static string? First(string d, string pat, bool deep = false) { try { return Directory.Exists(d) ? Directory.EnumerateFiles(d, pat, new EnumerationOptions { RecurseSubdirectories = deep, MaxRecursionDepth = 4, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }).FirstOrDefault() : null; } catch (IOException) { return null; } }

    /// <summary>جذر البرنامج. ألعاب Unreal ملفها الفعلي داخل Game\Binaries\Win64، واللعبة كلها أعلى منه.</summary>
    public static string Root(string file)
    {
        var d = Path.GetDirectoryName(Path.GetFullPath(file))!; var p = Path.GetDirectoryName(d); if (p != null && Path.GetFileName(d) is "Win64" or "Win32" or "WinGDK" && Path.GetFileName(p) == "Binaries" && Path.GetDirectoryName(Path.GetDirectoryName(p)) is { } r && Directory.Exists(Path.Combine(r, "Engine"))) return r;
        // برامج مثل OBS وKiCad: ملفها داخل bin، وبقية البرنامج بجانب bin
        var top = d; while (Path.GetFileName(top).ToLowerInvariant() is "bin" or "64bit" or "32bit" or "x64" or "win64" && Path.GetDirectoryName(top) is { } up && Path.GetDirectoryName(up) != null) top = up; if (top != d && !Path.GetFileName(top).StartsWith("Program Files", StringComparison.OrdinalIgnoreCase) && First(d, "*.deps.json") == null && !File.Exists(Path.Combine(top, "build.ps1")) && !Directory.EnumerateFiles(top, "*.csproj").Any()) return top; return d;
    }

    public static ProgramKind? Detect(string file)
    {
        var d = Root(file); var n = Path.GetFileNameWithoutExtension(file); bool F(string f) => File.Exists(Path.Combine(d, f)); bool D(string f) => Directory.Exists(Path.Combine(d, f)); string P(string f) => Path.Combine(d, f);
        if (D(n + "_Data") && (F("UnityPlayer.dll") || D(n + "_Data/Managed") || F("GameAssembly.dll")))
        {
            if (F("GameAssembly.dll")) return new("Unity game (IL2CPP)", "Its C# was compiled to machine code before release, so the C# source is not in the files. The game code is read as assembly from GameAssembly.dll.", P("GameAssembly.dll"));
            var m = P(n + "_Data/Managed/Assembly-CSharp.dll"); return new("Unity game", "The game's C# is recovered. Scenes, models and sounds stay in the exact copy.", null, File.Exists(m) ? m : null);
        }
        if (D("Engine") && Directory.Exists(d) && Directory.GetDirectories(d).Select(x => Path.Combine(x, "Binaries", "Win64")).Concat(Directory.GetDirectories(d).Select(x => Path.Combine(x, "Binaries", "WinGDK"))).Where(x => !x.StartsWith(P("Engine") + "\\")).Select(x => First(x, "*-Shipping.exe") ?? First(x, "*.exe")).FirstOrDefault(x => x != null) is { } ue) return new("Unreal Engine game", "Its code is C++ and is read as assembly. Levels, models and Blueprints stay in the .pak files of the exact copy.", ue.Equals(Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase) ? null : ue);
        if ((F(n + ".pck") ? P(n + ".pck") : GodotPack.IsPack(file) ? file : null) is { } pck) return new("Godot game", "The game's files are taken out of its pack.", null, null, pck);
        if (D("www/js") || F("js/rpg_core.js") || F("js/rmmz_core.js")) return new("RPG Maker or web game", "The game's JavaScript and data can be edited.");
        if (F("data.win")) return new("GameMaker game", "Its scripts are compiled inside data.win and stay in the exact copy."); if (D("renpy")) return new("Ren'Py game", "Scripts that ship as .rpy can be edited. Compiled .rpyc and .rpa files stay in the exact copy.");
        if (F("love.dll")) return new("LÖVE game", "Lua files that ship beside the game can be edited."); if (F("flutter_windows.dll")) return new("Flutter app", "Its Dart code is compiled into data/app.so. Settings and assets can be read."); if (First(d, "RGSS*.dll") != null || First(P("System"), "RGSS*.dll") != null) return new("RPG Maker (classic) game", "Its data archive stays in the exact copy.");
        if (F("bin/engine.dll") || F("bin/win64/engine2.dll")) return new("Source engine game", "Scripts and settings that ship as text can be edited."); if (F("resources/app.asar") || D("resources/app")) return null; if (F("libcef.dll")) return new("app with a web interface (Chromium)", "Its screens are web code and can be edited. The rest is C++.");
        if (First(d, "*.jar") != null || First(P("lib"), "*.jar") != null || First(P("app"), "*.jar") != null) return new("Java program", "Its classes stay in the .jar files of the exact copy."); if (F("Qt6Core.dll") || F("Qt5Core.dll")) return new("Qt app (C++)", "Its code is C++ and is read as assembly."); return null;
    }
}

/// <summary>ملف محتوى Godot ‏(‎.pck أو داخل exe). لا يفتح الحزم المشفّرة.</summary>
public static class GodotPack
{
    const uint Magic = 0x43504447; // GDPC
    static long Start(FileStream f, BinaryReader r) { if (f.Length < 100) return -1; f.Position = 0; if (r.ReadUInt32() == Magic) return 0; f.Position = f.Length - 12; long size = r.ReadInt64(); if (r.ReadUInt32() != Magic || size <= 0 || size > f.Length - 12) return -1; long at = f.Length - 12 - size; f.Position = at; return r.ReadUInt32() == Magic ? at : -1; }
    public static bool IsPack(string file) { try { using var f = File.OpenRead(file); using var r = new BinaryReader(f); return Start(f, r) >= 0; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; } }
    public static int Extract(string file, string dir, CancellationToken ct = default)
    {
        using var f = File.OpenRead(file); using var r = new BinaryReader(f); long start = Start(f, r); if (start < 0) throw new InvalidOperationException("This is not a Godot pack."); uint ver = r.ReadUInt32(); r.ReadUInt32(); r.ReadUInt32(); r.ReadUInt32(); if (ver is 0 or > 3) throw new InvalidOperationException($"Godot pack version {ver} is not known.");
        long origin = 0; if (ver >= 2) { uint flags = r.ReadUInt32(); if ((flags & 1) != 0) throw new InvalidOperationException("The game's pack is encrypted by its maker, so it was only copied."); origin = r.ReadInt64(); if ((flags & 2) != 0) origin += start; if (ver == 3) f.Position = start + r.ReadInt64(); else f.Position += 64; } else f.Position += 64;
        int count = r.ReadInt32(); if (count is < 0 or > 500_000) throw new InvalidOperationException("Damaged pack."); var root = Path.GetFullPath(dir) + "\\"; long total = 0; int n = 0; var list = new List<(string, long, long)>();
        for (int i = 0; i < count; i++) { int len = r.ReadInt32(); if (len is <= 0 or > 4096) throw new InvalidOperationException("Damaged pack."); var name = Encoding.UTF8.GetString(r.ReadBytes(len)).TrimEnd('\0'); long at = r.ReadInt64(), size = r.ReadInt64(); f.Position += 16; bool enc = ver >= 2 && (r.ReadUInt32() & 1) != 0; if (!enc) list.Add((name.Replace("res://", ""), origin + at, size)); }
        var buf = new byte[81920]; foreach (var (name, at, len) in list)
        {
            ct.ThrowIfCancellationRequested(); if (at < 0 || len < 0 || at + len > f.Length || (total += len) > 8L << 30) throw new InvalidOperationException("Damaged pack."); if (name.StartsWith("user://")) continue; var full = Path.GetFullPath(Path.Combine(dir, name)); if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || name.Contains(':')) throw new InvalidOperationException("Unsafe path in the pack.");
            Directory.CreateDirectory(Path.GetDirectoryName(full)!); f.Position = at; using var o = File.Create(full); long left = len; while (left > 0) { int g = f.Read(buf, 0, (int)Math.Min(buf.Length, left)); if (g == 0) break; o.Write(buf, 0, g); left -= g; } n++;
        }
        return n;
    }
}
