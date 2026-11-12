using System.Windows;

namespace FH6Manager.App;

public partial class App : Application
{
    public static string? RootOverride { get; private set; }
    public static string? ScreenshotPath { get; private set; }
    public static string? BackupScreenshotPath { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        for (var i = 0; i < e.Args.Length - 1; i++)
        {
            switch (e.Args[i])
            {
                case "--root": RootOverride = e.Args[i + 1]; break;
                case "--screenshot": ScreenshotPath = e.Args[i + 1]; break;
                case "--screenshot-backup": BackupScreenshotPath = e.Args[i + 1]; break;
            }
        }

        base.OnStartup(e);
    }
}
