using System.ComponentModel;
using System.Diagnostics;
using InstallChangeTracker.App.Windows;
using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Snapshots;
using InstallChangeTracker.Core.Storage;
using InstallChangeTracker.Core.Undo;

namespace InstallChangeTracker.App.Ui;

/// <summary>Everything the windows share: storage, snapshotting, undo, and launching Windows' own tools.</summary>
internal sealed class AppServices
{
    private AppServices(JsonStore store)
    {
        Store = store;
        Settings = store.LoadSettings();
    }

    public JsonStore Store { get; }
    public AppSettings Settings { get; }
    public WindowsSystemInfo SystemInfo { get; } = new();
    public bool IsElevated => SystemInfo.IsElevated;
    public TimeZoneInfo Zone => TimeZoneInfo.Local;

    public static AppServices Create()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InstallChangeTracker");
        return new AppServices(new JsonStore(root));
    }

    public static Icon AppIcon { get; } = LoadIcon();

    public SnapshotTaker NewSnapshotTaker() => new(Collectors.All(), SystemInfo, TimeProvider.System);

    public UndoRunner NewUndoRunner() => new(new WindowsSystemEditor(), TimeProvider.System);

    public UndoOptions UndoOptions => new() { NewServiceStartType = Settings.NewServiceStartType };

    public void SaveSettings() => Store.SaveSettings(Settings);

    public string Time(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, Zone).ToString("yyyy-MM-dd HH:mm");

    /// <summary>Restarts this app with administrator rights. Returns false if the user said no.</summary>
    public static bool RestartAsAdmin()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return false; // The user chose No on the UAC prompt.
        }
    }

    public static void Open(string target, string? arguments = null)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, Arguments = arguments ?? "" });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show($"Windows couldn't open {target}: {ex.Message}", "Install Change Tracker", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    public static void ShowInExplorer(string path)
    {
        if (File.Exists(path))
        {
            Open("explorer.exe", $"/select,\"{path}\"");
        }
        else if (Directory.Exists(path))
        {
            Open("explorer.exe", $"\"{path}\"");
        }
        else
        {
            MessageBox.Show($"{path} isn't there any more.", "Install Change Tracker", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    /// <summary>The Windows tool where the user can look at, or change, this kind of item.</summary>
    public static (string Label, Action Open)? WindowsToolFor(ItemCategory category, SnapshotItem item) => category switch
    {
        ItemCategory.InstalledProgram => ("Open Installed apps", () => Open("ms-settings:appsfeatures")),
        ItemCategory.Service => ("Open Services", () => Open("services.msc")),
        ItemCategory.StartupEntry => ("Open Startup apps", () => Open("ms-settings:startupapps")),
        ItemCategory.ScheduledTask => ("Open Task Scheduler", () => Open("taskschd.msc")),
        ItemCategory.FileAssociation => ("Open Default apps", () => Open("ms-settings:defaultapps")),
        ItemCategory.EnvironmentVariable => ("Open Environment Variables", () => Open("rundll32.exe", "sysdm.cpl,EditEnvironmentVariables")),
        ItemCategory.FirewallRule => ("Open Windows Firewall", () => Open("wf.msc")),
        ItemCategory.FileSystem when item.Get(Props.Path) is { } path => ("Show in Explorer", () => ShowInExplorer(path)),
        _ => null,
    };

    private static Icon LoadIcon()
    {
        using var stream = typeof(AppServices).Assembly.GetManifestResourceStream("app.ico");
        return stream is null ? SystemIcons.Application : new Icon(stream);
    }
}
