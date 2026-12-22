namespace DevLens.Core;

public enum ProjectSource { LocalFolder, Zip, GitHub, ExistingGit }
public enum IndexStatus { NotIndexed, Indexing, Indexed, Failed }

public class Project
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>المجلد الذي يُحلَّل (نسخة العمل داخل DevLens أو المجلد الأصلي).</summary>
    public string RootPath { get; set; } = "";
    public string SourceLocation { get; set; } = "";
    public ProjectSource Source { get; set; }
    public string? GitRemote { get; set; }
    public string? GitBranch { get; set; }
    public bool IsArchived { get; set; }
    public IndexStatus Status { get; set; }
    public string? StatusMessage { get; set; }
    public string? LanguagesJson { get; set; }
    public string? FrameworksJson { get; set; }
    public string? EntryPointsJson { get; set; }
    public string? SummaryJson { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastIndexedUtc { get; set; }
    public List<ProjectFile> Files { get; set; } = new();
    public List<Symbol> Symbols { get; set; } = new();
    public List<DependencyRef> Dependencies { get; set; } = new();
    public List<AnalysisRun> Runs { get; set; } = new();
}

public class ProjectFile
{
    public long Id { get; set; }
    public Guid ProjectId { get; set; }
    public string RelativePath { get; set; } = "";
    public string Language { get; set; } = "";
    public long SizeBytes { get; set; }
    public int LineCount { get; set; }
    public string Hash { get; set; } = "";
    public long LastWriteTicks { get; set; }
    public bool IsEntryPoint { get; set; }
    public bool IsConfig { get; set; }
    public string? Summary { get; set; }
}

public enum SymbolKind { Namespace, Class, Interface, Struct, Enum, Function, Method, Property, Module, Other }

public class Symbol
{
    public long Id { get; set; }
    public Guid ProjectId { get; set; }
    public string FilePath { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Container { get; set; }
    public SymbolKind Kind { get; set; }
    public int StartLine { get; set; }
    public int EndLine { get; set; }
    public string? Signature { get; set; }
    /// <summary>"parser" = AST حقيقي (Roslyn)، "heuristic" = تعبيرات نمطية.</summary>
    public string Origin { get; set; } = "heuristic";
}

public enum DependencyKind { Import, Package }

public class DependencyRef
{
    public long Id { get; set; }
    public Guid ProjectId { get; set; }
    public string FilePath { get; set; } = "";
    public DependencyKind Kind { get; set; }
    public string Target { get; set; } = "";
    public string? Version { get; set; }
    public bool IsExternal { get; set; }
}

public class AnalysisRun
{
    public long Id { get; set; }
    public Guid ProjectId { get; set; }
    public DateTime StartedUtc { get; set; }
    public DateTime? FinishedUtc { get; set; }
    public int FilesScanned { get; set; }
    public int FilesReindexed { get; set; }
    public int FilesRemoved { get; set; }
    public int SymbolsFound { get; set; }
    public string? Error { get; set; }
}

public record IndexProgress(string Phase, int Done, int Total);

public record ProjectWarning(string Code, string Message);

public record ImportResult(Project? Project, IReadOnlyList<ProjectWarning> Warnings, string? Error)
{
    public bool Ok => Project != null && Error == null;
}

public record CodeChunk(string Project, string FilePath, int StartLine, int EndLine, string Text, double Score, string Reason);

public record ContextPackage(
    string Query,
    IReadOnlyList<CodeChunk> Chunks,
    IReadOnlyList<string> Projects,
    int FileCount,
    int EstimatedTokens,
    int BudgetTokens,
    bool Truncated,
    string Rendered)
{
    /// <summary>نتائج مرتبطة لم يتسع لها الحد (نذكر مكانها فقط).</summary>
    public IReadOnlyList<CodeChunk> More { get; init; } = Array.Empty<CodeChunk>();
}
