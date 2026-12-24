using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Snapshots;
using Microsoft.Win32;

namespace InstallChangeTracker.App.Windows;

/// <summary>
/// Services or drivers (depending on <see cref="Category"/>), read from HKLM\SYSTEM\CurrentControlSet\Services.
/// </summary>
public sealed class ServiceCollector : ISnapshotCollector
{
    internal const string ServicesPath = @"SYSTEM\CurrentControlSet\Services";

    // SERVICE_KERNEL_DRIVER | SERVICE_FILE_SYSTEM_DRIVER | SERVICE_RECOGNIZER_DRIVER
    private const int DriverTypes = 0x0B;
    // SERVICE_WIN32_OWN_PROCESS | SERVICE_WIN32_SHARE_PROCESS
    private const int ServiceTypes = 0x30;
    // SERVICE_USERSERVICE_INSTANCE: per-user copies like "CDPUserSvc_1a2b3", whose names change every sign-in.
    private const int UserServiceInstance = 0x80;

    public ServiceCollector(ItemCategory category)
    {
        if (category is not (ItemCategory.Service or ItemCategory.Driver))
        {
            throw new ArgumentOutOfRangeException(nameof(category), category, "Only Service and Driver are supported.");
        }

        Category = category;
    }

    public ItemCategory Category { get; }

    public void Collect(ICollectorSink sink, CancellationToken cancellationToken)
    {
        using var services = Reg.Open(RegistryHive.LocalMachine, RegistryView.Registry64, ServicesPath, sink);
        if (services is null)
        {
            return;
        }

        var wantDrivers = Category == ItemCategory.Driver;
        foreach (var name in Reg.SubKeyNames(services, sink))
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var key = Reg.OpenSub(services, name, sink);
            if (Reg.Int(key, "Type") is not { } type || (type & UserServiceInstance) != 0)
            {
                continue;
            }

            var isDriver = (type & DriverTypes) != 0;
            var isService = !isDriver && (type & ServiceTypes) != 0;
            if (wantDrivers ? !isDriver : !isService)
            {
                continue;
            }

            var rawDisplayName = Reg.Text(key, "DisplayName");
            var displayName = string.IsNullOrWhiteSpace(rawDisplayName) || Reg.IsResourceString(rawDisplayName)
                ? name
                : rawDisplayName;
            var start = ServiceStartTypes.FromRegistry(Reg.Int(key, "Start") ?? -1, Reg.Int(key, "DelayedAutostart") == 1);

            var item = Items.New(Category, name, displayName)
                .Set(Props.ServiceName, name)
                .Set(Props.StartType, start.ToString())
                .Set(Props.ImagePath, Reg.Text(key, "ImagePath"));
            if (rawDisplayName is not null && rawDisplayName != displayName)
            {
                item.Set("Display Name Raw", rawDisplayName);
            }

            if (!wantDrivers)
            {
                item.Set(Props.Account, Reg.Text(key, "ObjectName"));
            }

            var description = Reg.Text(key, "Description");
            if (!Reg.IsResourceString(description))
            {
                item.Set("Description", description);
            }

            sink.Add(item);
        }
    }
}
