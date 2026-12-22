using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using DevLens.Core;
using DevLens.Database;

namespace DevLens.AI;

public interface IAiProvider
{
    string Name { get; }
    Task<(bool Ok, string Message)> CheckAsync(CancellationToken ct);
    Task<string> CompleteAsync(string system, string user, CancellationToken ct);
}

public sealed class OllamaProvider : IAiProvider
{
    readonly HttpClient _h; readonly string _model; public string Name { get; }
    public OllamaProvider(string name, string baseUrl, string model) { Name = name; _model = model; _h = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromMinutes(10) }; }
    public async Task<(bool, string)> CheckAsync(CancellationToken ct)
    {
        try { var r = await _h.GetAsync("api/tags", ct); if (!r.IsSuccessStatusCode) return (false, "HTTP " + (int)r.StatusCode); var names = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("models").EnumerateArray().Select(m => m.GetProperty("name").GetString()).ToList(); return (true, names.Count == 0 ? "Ollama is running but no models are installed." : "Models: " + string.Join(", ", names.Take(8))); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return (false, "Could not reach Ollama (is it running?): " + ex.Message); }
    }
    public async Task<string> CompleteAsync(string system, string user, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { model = _model, stream = false, messages = new[] { new { role = "system", content = system }, new { role = "user", content = user } } });
        var r = await _h.PostAsync("api/chat", new StringContent(body, Encoding.UTF8, "application/json"), ct); var t = await r.Content.ReadAsStringAsync(ct);
        if (!r.IsSuccessStatusCode) throw new InvalidOperationException($"Ollama HTTP {(int)r.StatusCode}: {t}");
        return JsonDocument.Parse(t).RootElement.GetProperty("message").GetProperty("content").GetString() ?? "";
    }
}

public sealed class OpenAiCompatibleProvider : IAiProvider
{
    readonly HttpClient _h; readonly string _model; public string Name { get; }
    public OpenAiCompatibleProvider(string name, string baseUrl, string model, string? key) { Name = name; _model = model; _h = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromMinutes(10) }; if (key != null) _h.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key); }
    public async Task<(bool, string)> CheckAsync(CancellationToken ct)
    {
        try { var r = await _h.GetAsync("models", ct); return r.IsSuccessStatusCode ? (true, "connected") : (false, "HTTP " + (int)r.StatusCode + (r.StatusCode == System.Net.HttpStatusCode.Unauthorized ? " — an API key is required" : "")); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return (false, "Could not connect: " + ex.Message); }
    }
    public async Task<string> CompleteAsync(string system, string user, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { model = _model, messages = new[] { new { role = "system", content = system }, new { role = "user", content = user } } });
        var r = await _h.PostAsync("chat/completions", new StringContent(body, Encoding.UTF8, "application/json"), ct); var t = await r.Content.ReadAsStringAsync(ct);
        if (!r.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)r.StatusCode}: {t}");
        return JsonDocument.Parse(t).RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
    }
}

/// <summary>Anthropic Messages API الرسمي (مفتاح API — اشتراك Claude على الويب لا يمنح وصولاً للـAPI).</summary>
public sealed class AnthropicProvider : IAiProvider
{
    readonly HttpClient _h; readonly string _model; readonly bool _hasKey; public string Name { get; }
    public AnthropicProvider(string name, string baseUrl, string model, string? key)
    {
        Name = name; _model = model; _hasKey = key != null; _h = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromMinutes(10) };
        if (key != null) _h.DefaultRequestHeaders.Add("x-api-key", key); _h.DefaultRequestHeaders.Add("anthropic-version", "2023-06-01");
    }
    public Task<(bool, string)> CheckAsync(CancellationToken ct) => Task.FromResult(_hasKey ? (true, "API key stored (not verified with a real request).") : (false, "No API key. Add one from the plugin card (advanced connection)."));
    public async Task<string> CompleteAsync(string system, string user, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { model = _model, max_tokens = 4096, system, messages = new[] { new { role = "user", content = user } } });
        var r = await _h.PostAsync("v1/messages", new StringContent(body, Encoding.UTF8, "application/json"), ct); var t = await r.Content.ReadAsStringAsync(ct);
        if (!r.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)r.StatusCode}: {t}");
        return string.Concat(JsonDocument.Parse(t).RootElement.GetProperty("content").EnumerateArray().Where(c => c.GetProperty("type").GetString() == "text").Select(c => c.GetProperty("text").GetString()));
    }
}

/// <summary>Gemini API الرسمي (مفتاح API).</summary>
public sealed class GeminiProvider : IAiProvider
{
    readonly HttpClient _h; readonly string _model; readonly bool _hasKey; public string Name { get; }
    public GeminiProvider(string name, string baseUrl, string model, string? key)
    { Name = name; _model = model; _hasKey = key != null; _h = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromMinutes(10) }; if (key != null) _h.DefaultRequestHeaders.Add("x-goog-api-key", key); }
    public Task<(bool, string)> CheckAsync(CancellationToken ct) => Task.FromResult(_hasKey ? (true, "API key stored (not verified with a real request).") : (false, "No API key. Add one from the plugin card."));
    public async Task<string> CompleteAsync(string system, string user, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { systemInstruction = new { parts = new[] { new { text = system } } }, contents = new[] { new { role = "user", parts = new[] { new { text = user } } } } });
        var r = await _h.PostAsync($"v1beta/models/{_model}:generateContent", new StringContent(body, Encoding.UTF8, "application/json"), ct); var t = await r.Content.ReadAsStringAsync(ct);
        if (!r.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)r.StatusCode}: {t}");
        return string.Concat(JsonDocument.Parse(t).RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts").EnumerateArray().Select(x => x.GetProperty("text").GetString()));
    }
}

/// <summary>أداة سطر أوامر رسمية (مثل claude -p). الأمر وصلاحية exec معلنان في الإضافة؛ الموجّه يُمرَّر عبر stdin فقط (لا حقن أوامر).</summary>
public sealed class CliProvider : IAiProvider
{
    readonly string _cmd; readonly List<string> _args; public string Name { get; }
    public CliProvider(string name, string cmd, List<string> args) { Name = name; _cmd = cmd; _args = args; }
    string? Resolve() => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Where(Directory.Exists).SelectMany(d => new[] { ".exe", ".cmd", ".bat" }.Select(e => Path.Combine(d, _cmd + e))).FirstOrDefault(File.Exists);
    public Task<(bool, string)> CheckAsync(CancellationToken ct) { var p = Resolve(); return Task.FromResult(p != null ? (true, "Found: " + p) : (false, $"Command '{_cmd}' not found on PATH.")); }
    public async Task<string> CompleteAsync(string system, string user, CancellationToken ct)
    {
        var exe = Resolve() ?? throw new InvalidOperationException($"Command '{_cmd}' not found on PATH.");
        var psi = new System.Diagnostics.ProcessStartInfo { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8 };
        if (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) psi.FileName = exe; else { psi.FileName = "cmd.exe"; psi.ArgumentList.Add("/c"); psi.ArgumentList.Add(exe); }
        foreach (var a in _args) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!; var o = p.StandardOutput.ReadToEndAsync(ct); var e = p.StandardError.ReadToEndAsync(ct);
        await p.StandardInput.WriteAsync(system + "\n\n" + user); p.StandardInput.Close();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(TimeSpan.FromMinutes(10));
        try { await p.WaitForExitAsync(cts.Token); } catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw new InvalidOperationException("The command timed out or was cancelled."); }
        if (p.ExitCode != 0) throw new InvalidOperationException($"{_cmd} exited with {p.ExitCode}: {await e}");
        return (await o).Trim();
    }
}

public sealed class AiHub
{
    readonly PluginManager _pm; readonly IDbFactory _f; readonly string _data;
    public AiHub(PluginManager pm, IDbFactory f, string dataDir) { _pm = pm; _f = f; _data = dataDir; }

    public async Task<List<(PluginRecord Rec, IAiProvider Provider)>> ProvidersAsync()
    {
        var res = new List<(PluginRecord, IAiProvider)>();
        foreach (var r in (await _pm.ListAsync()).Where(p => p.Enabled && p.Kind == "ai-provider"))
        {
            var m = _pm.Load(r); if (m?.Provider == null) continue; var s = m.Provider;
            var key = s.Auth == "apikey" ? KeyStore.Load(_data, r.PluginId) : null;
            IAiProvider? p = s.Type switch { "ollama" => new OllamaProvider(r.Name, s.BaseUrl, s.DefaultModel), "openai-compatible" => new OpenAiCompatibleProvider(r.Name, s.BaseUrl, s.DefaultModel, key), "anthropic" => new AnthropicProvider(r.Name, s.BaseUrl, s.DefaultModel, key), "gemini" => new GeminiProvider(r.Name, s.BaseUrl, s.DefaultModel, key), "cli" => new CliProvider(r.Name, s.Command, s.Args), _ => null };
            if (p != null) res.Add((r, p));
        }
        return res;
    }

    public const string SystemPrompt = "You are DevLens' engineering assistant. Use ONLY the provided code snippets and analysis. Distinguish: Confirmed, Strong indication, Hypothesis, Unknown. If the context is insufficient say exactly what extra code you need. Never invent files, functions or behavior. When proposing file changes, output each as:\n<<<FILE path/relative.ext>>>\n(full new file content)\n<<<END>>>";

    /// <summary>يتطلب consent=true (المستخدم راجع السياق ووافق صراحةً). يسجّل الحجم فقط، لا المحتوى.</summary>
    public async Task<string> AskAsync(IAiProvider provider, string question, string context, bool consent, CancellationToken ct)
    {
        if (!consent) throw new InvalidOperationException("Sending requires explicit user consent.");
        var prompt = (context.Length > 0 ? context + "\n\n" : "") + "# Question\n" + question;
        var answer = await provider.CompleteAsync(SystemPrompt, prompt, ct);
        await using var db = _f.Create();
        db.Operations.Add(new OperationLog { Kind = "ai", Title = "Request to " + provider.Name, Status = "applied", DetailJson = JsonSerializer.Serialize(new { sentChars = prompt.Length, estTokens = TokenEstimator.Estimate(prompt), answerChars = answer.Length }) });
        await db.SaveChangesAsync(ct); return answer;
    }

    public static List<(string Path, string Content)> ParseFileBlocks(string answer)
    {
        var res = new List<(string, string)>();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(answer, @"<<<FILE\s+(?<p>[^>\r\n]+?)>>>\r?\n(?<c>.*?)\r?\n<<<END>>>", System.Text.RegularExpressions.RegexOptions.Singleline))
            res.Add((m.Groups["p"].Value.Trim(), m.Groups["c"].Value));
        return res;
    }
}
