using System.Diagnostics;
using Xunit;
namespace DevLens.Tests;
/// <summary>«متصل الآن»: الخادم يسجّل اسم المتصل، وينظّفه عند الإغلاق.</summary>
public class LiveTests
{
    [Fact] public async Task Server_records_who_is_connected_and_cleans_up()
    {
        var data = Directory.CreateTempSubdirectory("dl_live").FullName; var dll = typeof(DevLens.Mcp.McpTools).Assembly.Location;
        var psi = new ProcessStartInfo("dotnet", $"exec \"{dll}\"") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false }; psi.Environment["DEVLENS_DATA"] = data; using var p = Process.Start(psi)!;
        await p.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"claude-code\"}}}"); await p.StandardInput.FlushAsync(); Assert.Contains("devlens", await p.StandardOutput.ReadLineAsync());
        var f = Path.Combine(data, "mcp-live", p.Id + ".txt"); Assert.Equal("claude-code", File.ReadAllText(f)); p.StandardInput.Close(); Assert.True(p.WaitForExit(10_000)); Assert.False(File.Exists(f)); Directory.Delete(data, true);
    }
}
