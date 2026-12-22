using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DevLens.Desktop;

public record ClaudeResult(bool Ok, string Text, int ToolCalls, double Seconds);

/// <summary>
/// يشغّل Claude Code المثبّت على الجهاز (بحساب المستخدم) ويربطه بخادم DevLens MCP فقط.
/// بلا أدوات ملفات أو أوامر: يقرأ ويقترح عبر DevLens، والموافقة تبقى للمستخدم.
/// </summary>
public static class ClaudeRunner
{
    public static readonly string[] Read = { "projects", "context", "outline", "read", "search", "changes", "map", "build", "skill", "memory" };
    public static string? Find()
    {
        foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)) try { var f = Path.Combine(d.Trim('"'), "claude.exe"); if (Path.IsPathFullyQualified(f) && File.Exists(f)) return f; } catch (ArgumentException) { }
        var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe"); if (File.Exists(home)) return home;
        // النسخة التي ينزّلها تطبيق Claude: claude-code/<إصدار>/<بصمة>/claude.exe
        var roots = new List<string> { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude") }; var cd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data");
        try
        {
            if (Directory.Exists(cd)) roots.AddRange(Directory.GetDirectories(cd, "claude_*"));
            return roots.Select(r => Path.Combine(r, "claude-code")).Where(Directory.Exists).SelectMany(r => Directory.EnumerateFiles(r, "claude.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3 })).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static async Task<ClaudeResult> RunAsync(string exe, string mcpExe, string dataDir, string prompt, IEnumerable<string> tools, Action<string>? tool, CancellationToken ct)
    {
        var work = Path.Combine(dataDir, "ai-run"); Directory.CreateDirectory(work); var cfg = Path.Combine(work, Guid.NewGuid().ToString("N") + ".json"); var sw = Stopwatch.StartNew(); int calls = 0; string text = ""; bool ok = false;
        await File.WriteAllTextAsync(cfg, new JsonObject { ["mcpServers"] = new JsonObject { ["devlens"] = new JsonObject { ["command"] = mcpExe, ["args"] = new JsonArray(), ["env"] = new JsonObject { ["DEVLENS_DATA"] = dataDir } } } }.ToJsonString(), ct);
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = work, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var a in new[] { "-p", "--mcp-config", cfg, "--strict-mcp-config", "--tools", "", "--allowedTools", string.Join(",", tools.Select(t => "mcp__devlens__devlens_" + t)), "--setting-sources", "", "--output-format", "stream-json", "--verbose", "--no-session-persistence" }) psi.ArgumentList.Add(a);
        if (psi.Environment.ContainsKey("CLAUDE_CODE_CHILD_SESSION")) foreach (var k in psi.Environment.Keys.Where(k => k.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase)).ToList()) psi.Environment.Remove(k);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Claude did not start."); using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(TimeSpan.FromMinutes(12)); var err = p.StandardError.ReadToEndAsync(limit.Token);
        try
        {
            await p.StandardInput.WriteAsync(prompt.AsMemory(), limit.Token); p.StandardInput.Close();
            while (await p.StandardOutput.ReadLineAsync(limit.Token) is { } line)
            {
                try
                {
                    using var d = JsonDocument.Parse(line); var r = d.RootElement; if (!r.TryGetProperty("type", out var ty)) continue;
                    if (ty.GetString() == "result") { text = r.TryGetProperty("result", out var t) ? t.GetString() ?? "" : ""; ok = !(r.TryGetProperty("is_error", out var ie) && ie.GetBoolean()) && r.TryGetProperty("subtype", out var st) && st.GetString() == "success"; }
                    else if (ty.GetString() == "assistant" && r.TryGetProperty("message", out var m) && m.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.Array)
                        foreach (var x in c.EnumerateArray()) if (x.TryGetProperty("type", out var xt) && xt.GetString() == "tool_use") { calls++; tool?.Invoke((x.GetProperty("name").GetString() ?? "").Replace("mcp__devlens__devlens_", "")); }
                }
                catch (Exception e) when (e is JsonException or InvalidOperationException) { }
            }
            await p.WaitForExitAsync(limit.Token); if (text == "") text = (await err).Trim(); return new(ok, text.Length > 4000 ? text[..4000] : text, calls, sw.Elapsed.TotalSeconds);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(false, "Claude took longer than 12 minutes and was stopped.", calls, sw.Elapsed.TotalSeconds); }
        finally { try { if (!p.HasExited) p.Kill(true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } try { File.Delete(cfg); } catch (IOException) { } }
    }
}
