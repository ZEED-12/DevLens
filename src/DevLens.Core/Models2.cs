namespace DevLens.Core;

public enum ConnectionType { Dependency, Integration, SharedModule, DataExchange, ApiConnection, Replacement, MergeCandidate, Conflict, Custom }

public class Connection
{
    public long Id { get; set; }
    public Guid SourceProjectId { get; set; }
    public string SourcePath { get; set; } = "";
    public Guid TargetProjectId { get; set; }
    public string TargetPath { get; set; } = "";
    public ConnectionType Type { get; set; }
    public string Label { get; set; } = "";
    public string Reason { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public class NodeMeta
{
    public long Id { get; set; }
    public Guid ProjectId { get; set; }
    public string Path { get; set; } = "";
    public string? Label { get; set; }
    public string? Note { get; set; }
    public bool Bookmarked { get; set; }
}

public class OperationLog
{
    public long Id { get; set; }
    public string Kind { get; set; } = "";      // merge | modify | import | plugin | ai
    public Guid? ProjectId { get; set; }
    public string Title { get; set; } = "";
    public string DetailJson { get; set; } = "{}";
    public string Status { get; set; } = "";     // planned | applied | rolled-back | failed
    public string? BackupPath { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public class PluginRecord
{
    public long Id { get; set; }
    public string PluginId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Author { get; set; } = "";
    public string Kind { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string InstallPath { get; set; } = "";
    public string PermissionsJson { get; set; } = "[]";
    public string SignatureStatus { get; set; } = "unsigned";
    public string ConfigJson { get; set; } = "{}";
    public DateTime InstalledUtc { get; set; } = DateTime.UtcNow;
}

public class MemoryNote
{
    public long Id { get; set; }
    public Guid ProjectId { get; set; }
    public string Topic { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>تعديل اقترحه ذكاء اصطناعي عبر MCP؛ لا يُكتب على القرص إلا بعد موافقة المستخدم في التطبيق.</summary>
public class PendingEdit
{
    public long Id { get; set; }
    public Guid ProjectId { get; set; }
    public string Path { get; set; } = "";
    public string NewContent { get; set; } = "";
    public string BaseHash { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Status { get; set; } = "pending";   // pending | applied | rejected | stale
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public static string HashOf(string? file) => file != null && File.Exists(file) ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))) : "";
}
