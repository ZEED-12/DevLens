using DevLens.Core;
using Microsoft.EntityFrameworkCore;

namespace DevLens.Database;

public class DevLensDb : DbContext
{
    readonly string _path;
    public DevLensDb(string dbPath) { _path = dbPath; }
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectFile> Files => Set<ProjectFile>();
    public DbSet<Symbol> Symbols => Set<Symbol>();
    public DbSet<DependencyRef> Dependencies => Set<DependencyRef>();
    public DbSet<AnalysisRun> Runs => Set<AnalysisRun>();
    public DbSet<Connection> Connections => Set<Connection>();
    public DbSet<NodeMeta> NodeMetas => Set<NodeMeta>();
    public DbSet<OperationLog> Operations => Set<OperationLog>();
    public DbSet<PluginRecord> Plugins => Set<PluginRecord>();
    public DbSet<MemoryNote> Memory => Set<MemoryNote>();
    public DbSet<PendingEdit> PendingEdits => Set<PendingEdit>();
    public DbSet<BuildSession> Builds => Set<BuildSession>();
    public DbSet<TokenStat> TokenStats => Set<TokenStat>();

    protected override void OnConfiguring(DbContextOptionsBuilder b) => b.UseSqlite($"Data Source={_path};Default Timeout=30");

    protected override void OnModelCreating(ModelBuilder m)
    {
        m.Entity<ProjectFile>().HasIndex(f => new { f.ProjectId, f.RelativePath }).IsUnique();
        m.Entity<Symbol>().HasIndex(s => new { s.ProjectId, s.Name });
        m.Entity<Symbol>().HasIndex(s => new { s.ProjectId, s.FilePath });
        m.Entity<DependencyRef>().HasIndex(d => new { d.ProjectId, d.Target });
        m.Entity<DependencyRef>().HasIndex(d => new { d.ProjectId, d.FilePath });
        m.Entity<TokenStat>().HasIndex(d => new { d.Day, d.Tool }).IsUnique();
        m.Entity<Project>().HasMany(p => p.Files).WithOne().HasForeignKey(f => f.ProjectId).OnDelete(DeleteBehavior.Cascade);
        m.Entity<Project>().HasMany(p => p.Symbols).WithOne().HasForeignKey(f => f.ProjectId).OnDelete(DeleteBehavior.Cascade);
        m.Entity<Project>().HasMany(p => p.Dependencies).WithOne().HasForeignKey(f => f.ProjectId).OnDelete(DeleteBehavior.Cascade);
        m.Entity<Project>().HasMany(p => p.Runs).WithOne().HasForeignKey(f => f.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }

    /// <summary>ينشئ الجداول + جدول FTS5 للبحث النصي في الكود.</summary>
    public void Initialize()
    {
        // إنشاء الجداول الناقصة فقط (يدعم قواعد بيانات أُنشئت بنسخ أقدم)
        Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL"); // التطبيق وخادم MCP يقرآن ويكتبان معاً
        var script = Database.GenerateCreateScript();
        foreach (var raw in script.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var st = raw.Trim(); if (st.Length == 0) continue;
            st = System.Text.RegularExpressions.Regex.Replace(st, @"^CREATE (UNIQUE )?(TABLE|INDEX) ", m => $"CREATE {m.Groups[1].Value}{m.Groups[2].Value} IF NOT EXISTS ");
            Database.ExecuteSqlRaw(st);
        }
        Database.ExecuteSqlRaw("CREATE TABLE IF NOT EXISTS chunk_map(rowid INTEGER PRIMARY KEY AUTOINCREMENT, projectId TEXT NOT NULL, path TEXT NOT NULL)");
        Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS ix_chunk_map ON chunk_map(projectId, path)");
        // chunk_fts2: مقاطع على حدود الدوال + عمود ident (الأسماء مفككة: ExtractSafe ← extract safe)
        Database.ExecuteSqlRaw("CREATE VIRTUAL TABLE IF NOT EXISTS chunk_fts2 USING fts5(projectId UNINDEXED, path UNINDEXED, startLine UNINDEXED, endLine UNINDEXED, content, ident, tokenize='unicode61 remove_diacritics 2')");
        if (Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_master WHERE name='chunk_fts'").Single() > 0)
        {
            // ترقية من نسخة أقدم: نفرّغ الفهرس النصي ونجبر إعادة الفهرسة
            using var tx = Database.BeginTransaction();
            Database.ExecuteSqlRaw("DROP TABLE chunk_fts"); Database.ExecuteSqlRaw("DELETE FROM chunk_map");
            Database.ExecuteSqlRaw("UPDATE Files SET Hash='', LastWriteTicks=0"); Database.ExecuteSqlRaw("UPDATE Projects SET Status=0 WHERE Status=2");
            tx.Commit();
        }
    }
}

public interface IDbFactory { DevLensDb Create(); }

public sealed class DbFactory : IDbFactory
{
    readonly string _path;
    static readonly object Gate = new();
    bool _init;
    public DbFactory(string dbPath)
    {
        _path = dbPath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dbPath))!);
    }
    public DevLensDb Create()
    {
        var db = new DevLensDb(_path);
        lock (Gate) { if (!_init) { db.Initialize(); _init = true; } }
        return db;
    }
}
