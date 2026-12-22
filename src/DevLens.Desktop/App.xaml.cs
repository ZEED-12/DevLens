using System.IO;
using System.Windows;
using DevLens.CodeIntelligence;
using DevLens.Database;
using DevLens.Infrastructure;
using DevLens.MergeEngine;
using DevLens.AI;
using DevLens.ProjectGraph;
using Microsoft.Extensions.DependencyInjection;

namespace DevLens.Desktop;

public partial class App : Application
{
    public static IServiceProvider Services { get; private set; } = null!;
    public static string DataDir { get; private set; } = "";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (Cli.HandleLogo(e.Args) | Cli.HandlePack(e.Args)) { Shutdown(); return; }
        var sh = Array.IndexOf(e.Args, "--shots"); if (sh >= 0) { Directory.CreateDirectory(e.Args[sh + 1]); Cli.LogDir = e.Args[sh + 1]; }
        DispatcherUnhandledException += (_, a) => { Cli.Log("UNHANDLED " + a.Exception); if (Cli.LogDir != null) { a.Handled = true; if (MainWindow is not { IsLoaded: true }) Environment.Exit(3); return; } MessageBox.Show(a.Exception.Message, "DevLens", MessageBoxButton.OK, MessageBoxImage.Error); a.Handled = true; };
        var data = Environment.GetEnvironmentVariable("DEVLENS_DATA")
                   ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DevLens");
        Directory.CreateDirectory(data);
        DataDir = data; Loc.Init(data); var sc = new ServiceCollection();
        sc.AddSingleton<MergePlanner>(); sc.AddSingleton<Composer>(); sc.AddSingleton(p => new MergeExecutor(p.GetRequiredService<IDbFactory>(), data)); sc.AddSingleton(p => new ModificationService(p.GetRequiredService<IDbFactory>(), data));
        sc.AddSingleton(p => new PluginManager(p.GetRequiredService<IDbFactory>(), data)); sc.AddSingleton(p => new AiHub(p.GetRequiredService<PluginManager>(), p.GetRequiredService<IDbFactory>(), data));
        sc.AddSingleton<TreeController>();
        sc.AddSingleton<IDbFactory>(_ => new DbFactory(Path.Combine(data, "devlens.db")));
        sc.AddSingleton(p => new ProjectImporter(p.GetRequiredService<IDbFactory>(), Path.Combine(data, "workspace")));
        sc.AddSingleton<Indexer>(); sc.AddSingleton<SearchService>(); sc.AddSingleton<ContextBuilder>();
        sc.AddSingleton<MainViewModel>(); sc.AddSingleton<MainWindow>();
        Services = sc.BuildServiceProvider();
        var w = Services.GetRequiredService<MainWindow>(); MainWindow = w;
        var si = Array.IndexOf(e.Args, "--shots"); if (si >= 0) w.Loaded += async (_, _) => { try { await Cli.RunShots(e.Args[si + 1]); } catch (Exception ex) { File.WriteAllText(Path.Combine(e.Args[si + 1], "error.txt"), ex.ToString()); Shutdown(); } };
        var ta = Array.IndexOf(e.Args, "--try-ai"); if (ta >= 0) { Directory.CreateDirectory(e.Args[ta + 1]); Cli.LogDir = e.Args[ta + 1]; w.Loaded += async (_, _) => { try { await Cli.TryAi(e.Args[ta + 1]); } catch (Exception ex) { Cli.Log("FAILED " + ex); Shutdown(); } }; }
        w.Show();
    }
}
