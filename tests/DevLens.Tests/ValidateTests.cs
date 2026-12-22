using DevLens.MergeEngine; using Xunit;
namespace DevLens.Tests;
public class ValidateTests
{
    /// <summary>ملف البناء داخل src: لازم ينبني فعلاً، والخطأ الذي لا تكشفه الصياغة لازم يظهر.</summary>
    [Fact] public async Task Builds_a_project_file_that_is_not_in_the_root()
    {
        var d = Directory.CreateTempSubdirectory("dl_val").FullName; var src = Directory.CreateDirectory(Path.Combine(d, "src")).FullName;
        File.WriteAllText(Path.Combine(src, "A.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>"); File.WriteAllText(Path.Combine(src, "A.cs"), "class A { Missing x; }");
        var bad = await MergeExecutor.ValidateAsync(d, default, true); Assert.False(bad.Ok, string.Join("\n", bad.Messages));
        File.WriteAllText(Path.Combine(src, "A.cs"), "class A { int x; }"); var good = await MergeExecutor.ValidateAsync(d, default, true); Assert.True(good.Ok, string.Join("\n", good.Messages)); Assert.Contains(good.Messages, m => m.Contains("build succeeded"));
        Directory.Delete(d, true);
    }
}
