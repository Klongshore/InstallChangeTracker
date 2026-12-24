namespace InstallChangeTracker.Core.Model;

/// <summary>The kinds of things a snapshot records. Order is the order shown in the UI and reports.</summary>
public enum ItemCategory
{
    InstalledProgram,
    Service,
    Driver,
    StartupEntry,
    ScheduledTask,
    ShellExtension,
    FileAssociation,
    BrowserExtension,
    EnvironmentVariable,
    FirewallRule,
    FileSystem,
}

public static class ItemCategoryNames
{
    public static string Plural(ItemCategory category) => category switch
    {
        ItemCategory.InstalledProgram => "Installed programs",
        ItemCategory.Service => "Services",
        ItemCategory.Driver => "Drivers",
        ItemCategory.StartupEntry => "Startup entries",
        ItemCategory.ScheduledTask => "Scheduled tasks",
        ItemCategory.ShellExtension => "Shell extensions and context menus",
        ItemCategory.FileAssociation => "File associations",
        ItemCategory.BrowserExtension => "Browser extensions",
        ItemCategory.EnvironmentVariable => "Environment variables and PATH",
        ItemCategory.FirewallRule => "Firewall rules",
        ItemCategory.FileSystem => "Files and folders",
        _ => category.ToString(),
    };
}
