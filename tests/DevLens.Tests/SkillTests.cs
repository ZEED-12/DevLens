using System.Text.Json.Nodes;
using DevLens.Core; using DevLens.Mcp; using Xunit;
namespace DevLens.Tests;
public class SkillTests
{
    [Fact] public async Task Skills_and_rules_reach_the_ai_and_name_only_real_tools()
    {
        var data = Directory.CreateTempSubdirectory("dl_skill").FullName; var t = new McpTools(data); var all = SkillBook.All(); Assert.True(all.Count >= 15 && SkillBook.Rules.Count > 10); Assert.All(SkillBook.Rules, r => Assert.Contains(r, McpTools.Instructions));
        var tools = t.List().Select(x => x!["name"]!.GetValue<string>()).ToHashSet(); Assert.Contains("devlens_skill", tools);
        // كل أداة تذكرها مهارة أو قاعدة لازم تكون موجودة فعلاً
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(string.Join("\n", all.Select(s => s.Body)) + McpTools.Instructions, "devlens_[a-z_]+")) Assert.Contains(m.Value, tools);
        var names = all.Select(s => s.Name).ToHashSet(); foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(string.Join("\n", all.Select(s => s.Body)), @"\bre-[a-z]+\b")) Assert.Contains(m.Value, names);
        Assert.All(all, s => { Assert.True(s.Body.Length < 1800, s.Name); Assert.NotEqual(s.En, s.Ar); }); Assert.Contains("entry points", await t.CallAsync("devlens_skill", new JsonObject { ["name"] = "merge-review" })); Assert.Equal(all.Count, t.Prompts().Count); Assert.Null(t.Prompt("nope", null));
        Directory.CreateDirectory(Path.Combine(data, "skills")); File.WriteAllText(Path.Combine(data, "skills", "a.md"), "# my-skill | Mine | حقي\n1. Do it."); File.WriteAllText(Path.Combine(data, "skills", "b.md"), "# ../bad\nx"); Assert.Contains("Do it", await t.CallAsync("devlens_skill", new JsonObject { ["name"] = "my-skill" })); Assert.Equal(all.Count + 1, SkillBook.All(data).Count); Directory.Delete(data, true);
    }
}
