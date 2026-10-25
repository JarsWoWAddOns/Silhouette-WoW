using System.IO;
using System.Windows;
using Silhouette.Core;

namespace Silhouette.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        var logs = Path.Combine(AppSettings.AppDataDir, "logs");
        Directory.CreateDirectory(logs);
        Log.FilePath = Path.Combine(logs, $"silhouette-{DateTime.Now:yyyyMMdd}.log");

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error($"Unhandled: {args.Exception}");
            MessageBox.Show(args.Exception.Message, "Silhouette", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        base.OnStartup(e);
    }
}
