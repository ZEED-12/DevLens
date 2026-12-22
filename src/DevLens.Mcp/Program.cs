using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevLens.Mcp;

// خادم MCP (stdio، أو HTTP محلي). لا يرسل شيئاً لأي جهة.
var data = Environment.GetEnvironmentVariable("DEVLENS_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DevLens");
Directory.CreateDirectory(data);
var tools = new McpTools(data, remember: !args.Contains("--http"));
var utf8 = new UTF8Encoding(false);
var gate = new SemaphoreSlim(1, 1);

// يسجّل من المتصل الآن ليظهر في التطبيق (الاسم فقط، ويُحذف عند الإغلاق)
var live = Path.Combine(data, "mcp-live", Environment.ProcessId + ".txt");
void Live(string? who) { if (string.IsNullOrWhiteSpace(who)) return; try { Directory.CreateDirectory(Path.GetDirectoryName(live)!); File.WriteAllText(live, new string(who.Where(c => !char.IsControl(c)).Take(40).ToArray())); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { File.Delete(live); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } };

async Task<JsonObject?> Handle(JsonObject req)
{
    var id = req["id"]?.DeepClone(); var method = req["method"]?.GetValue<string>();
    if (id == null) return null;
    JsonObject Error(int code, string m) => new() { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["error"] = new JsonObject { ["code"] = code, ["message"] = m } };
    JsonNode result;
    switch (method)
    {
        case "initialize": Live(req["params"]?["clientInfo"]?["name"]?.GetValue<string>()); result = new JsonObject { ["protocolVersion"] = req["params"]?["protocolVersion"]?.GetValue<string>() ?? "2024-11-05", ["capabilities"] = new JsonObject { ["tools"] = new JsonObject(), ["prompts"] = new JsonObject() }, ["serverInfo"] = new JsonObject { ["name"] = "devlens", ["version"] = "2.3.0" }, ["instructions"] = McpTools.Instructions }; break;
        case "tools/list": result = new JsonObject { ["tools"] = tools.List() }; break;
        case "prompts/list": result = new JsonObject { ["prompts"] = tools.Prompts() }; break;
        case "prompts/get": if (tools.Prompt(req["params"]?["name"]?.GetValue<string>(), req["params"]?["arguments"]?["request"]?.GetValue<string>()) is not { } pr) return Error(-32602, "unknown prompt"); result = pr; break;
        case "ping": result = new JsonObject(); break;
        case "tools/call":
            string text; bool err = false; await gate.WaitAsync();
            try { var p = req["params"]!.AsObject(); text = await tools.CallAsync(p["name"]!.GetValue<string>(), p["arguments"]?.AsObject() ?? new JsonObject()); }
            catch (Exception ex) { text = "Error: " + ex.Message; err = true; }
            finally { gate.Release(); }
            result = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), ["isError"] = err }; break;
        default: return Error(-32601, "method not found");
    }
    return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
}

int hi = Array.IndexOf(args, "--http");
if (hi >= 0)
{
    int port = hi + 1 < args.Length && int.TryParse(args[hi + 1], out var pp) ? pp : 8765;
    var tokFile = Path.Combine(data, "mcp-token.txt");
    if (!File.Exists(tokFile)) File.WriteAllText(tokFile, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant());
    var expected = utf8.GetBytes("Bearer " + File.ReadAllText(tokFile).Trim());
    var l = new System.Net.HttpListener(); l.Prefixes.Add($"http://127.0.0.1:{port}/"); l.Start();
    Console.Error.WriteLine($"DevLens MCP (HTTP) on http://127.0.0.1:{port}/mcp  token file: {tokFile}");
    while (true)
    {
        var c = await l.GetContextAsync();
        _ = Task.Run(async () =>
        {
            void End(int code) { c.Response.StatusCode = code; c.Response.Close(); }
            try
            {
                var rq = c.Request;
                // المتصفحات ترسل Origin: نرفضه (حماية من DNS rebinding)، ونقبل Host المحلي فقط
                if (rq.Headers["Origin"] != null || rq.UserHostName is not { } h || !(h == $"127.0.0.1:{port}" || h == $"localhost:{port}")) { End(403); return; }
                if (!CryptographicOperations.FixedTimeEquals(utf8.GetBytes(rq.Headers["Authorization"] ?? ""), expected)) { End(401); return; }
                if (rq.HttpMethod != "POST") { End(405); return; }
                if (rq.ContentLength64 is < 0 or > 8_000_000) { End(413); return; }
                using var rd = new StreamReader(rq.InputStream, utf8); var r = await Handle(JsonNode.Parse(await rd.ReadToEndAsync())!.AsObject());
                if (r == null) { End(202); return; }
                c.Response.ContentType = "application/json"; c.Response.OutputStream.Write(utf8.GetBytes(r.ToJsonString())); c.Response.Close();
            }
            catch (Exception) { try { End(400); } catch { } }
        });
    }
}

var stdin = new StreamReader(Console.OpenStandardInput(), utf8);
var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" };
string? line;
while ((line = await stdin.ReadLineAsync()) != null)
{
    if (string.IsNullOrWhiteSpace(line)) continue;
    try { var r = await Handle(JsonNode.Parse(line)!.AsObject()); if (r != null) await stdout.WriteLineAsync(r.ToJsonString()); }
    catch (Exception ex) when (ex is JsonException or InvalidOperationException) { Console.Error.WriteLine("bad request: " + ex.Message); }
}
