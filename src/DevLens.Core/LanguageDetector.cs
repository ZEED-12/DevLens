namespace DevLens.Core;

public static class LanguageDetector
{
    static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = "C#", [".csx"] = "C#", [".vb"] = "VB.NET", [".fs"] = "F#",
        [".py"] = "Python", [".js"] = "JavaScript", [".mjs"] = "JavaScript", [".jsx"] = "JavaScript",
        [".ts"] = "TypeScript", [".tsx"] = "TypeScript", [".java"] = "Java", [".kt"] = "Kotlin",
        [".go"] = "Go", [".rs"] = "Rust", [".c"] = "C", [".h"] = "C", [".cpp"] = "C++", [".hpp"] = "C++", [".cc"] = "C++",
        [".rb"] = "Ruby", [".php"] = "PHP", [".swift"] = "Swift", [".lua"] = "Lua", [".luau"] = "Luau",
        [".sql"] = "SQL", [".sh"] = "Shell", [".ps1"] = "PowerShell", [".html"] = "HTML", [".css"] = "CSS",
        [".xaml"] = "XAML", [".json"] = "JSON", [".xml"] = "XML", [".yml"] = "YAML", [".yaml"] = "YAML",
        [".toml"] = "TOML", [".md"] = "Markdown", [".dart"] = "Dart", [".scala"] = "Scala", [".zig"] = "Zig", [".gd"] = "GDScript", [".ex"] = "Elixir", [".exs"] = "Elixir", [".m"] = "Objective-C", [".mm"] = "Objective-C",
        [".cxx"] = "C++", [".hh"] = "C++", [".cts"] = "TypeScript", [".mts"] = "TypeScript", [".cjs"] = "JavaScript", [".kts"] = "Kotlin", [".pyi"] = "Python", [".vue"] = "Vue", [".svelte"] = "Svelte",
        [".glsl"] = "Shader", [".hlsl"] = "Shader", [".shader"] = "Shader", [".wgsl"] = "Shader", [".cu"] = "C++", [".asm"] = "Assembly", [".s"] = "Assembly", [".proto"] = "Protobuf", [".graphql"] = "GraphQL",
        [".bat"] = "Batch", [".cmd"] = "Batch", [".gradle"] = "Gradle", [".cmake"] = "CMake", [".scss"] = "CSS", [".less"] = "CSS", [".rst"] = "Markdown", [".ini"] = "Config", [".props"] = "MSBuild", [".targets"] = "MSBuild", [".vcxproj"] = "MSBuild",
        [".csproj"] = "MSBuild", [".sln"] = "MSBuild",
    };
    static readonly HashSet<string> Config = new(StringComparer.OrdinalIgnoreCase)
    {
        "package.json","tsconfig.json","requirements.txt","pyproject.toml","pom.xml","build.gradle","go.mod","Cargo.toml",
        "Dockerfile","docker-compose.yml","appsettings.json","Makefile","CMakeLists.txt","composer.json","Gemfile","build.gradle.kts"
    };
    static readonly HashSet<string> Code = new()
    {
        "C#","VB.NET","F#","Python","JavaScript","TypeScript","Java","Kotlin","Go","Rust","C","C++","Ruby","PHP","Swift","Lua","Luau",
        "Dart","Scala","Zig","GDScript","Elixir","Objective-C","Vue","Svelte","Shader","Assembly","Shell","PowerShell"
    };
    public static readonly HashSet<string> IgnoredDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git","node_modules","bin","obj",".vs",".idea","__pycache__","dist","build","target","venv",".venv",".next",".nuxt",".gradle",".pytest_cache",".mypy_cache","Pods",".terraform",".svn",".hg"
    };

    public static string Detect(string path) =>
        Map.TryGetValue(Path.GetExtension(path), out var l) ? l : Path.GetFileName(path) switch { "Dockerfile" => "Docker", "Makefile" => "Make", "CMakeLists.txt" => "CMake", "requirements.txt" => "Config", "go.mod" => "Config", "Gemfile" => "Ruby", _ => "" };
    public static bool IsCode(string language) => Code.Contains(language);
    public static bool IsConfig(string path) =>
        Config.Contains(Path.GetFileName(path)) || path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase);
    public static bool IsText(string language) => language != "";
}
