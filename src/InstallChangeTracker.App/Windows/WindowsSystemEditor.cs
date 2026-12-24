using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Undo;
using Microsoft.Win32;

namespace InstallChangeTracker.App.Windows;

/// <summary>
/// Makes the small, reversible changes undo needs. Never deletes files or registry keys, only values.
/// </summary>
public sealed class WindowsSystemEditor : ISystemEditor
{
    // HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND) and (ERROR_PATH_NOT_FOUND): the task or its folder doesn't exist.
    private const int FileNotFound = unchecked((int)0x80070002);
    private const int PathNotFound = unchecked((int)0x80070003);

    public bool IsElevated => WindowsSystemInfo.CurrentProcessIsElevated();

    // ---- Registry ----

    public RegData? ReadValue(RegValueRef value)
    {
        using var key = OpenKey(value.Hive, value.View, value.KeyPath, writable: false);
        var data = key?.GetValue(value.ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (key is null || data is null)
        {
            return null;
        }

        var kind = key.GetValueKind(value.ValueName);
        return kind switch
        {
            RegistryValueKind.String => new RegData(RegKind.String, (string)data),
            RegistryValueKind.ExpandString => new RegData(RegKind.ExpandString, (string)data),
            RegistryValueKind.MultiString => new RegData(RegKind.MultiString, string.Join('\0', (string[])data)),
            RegistryValueKind.DWord => new RegData(RegKind.DWord, unchecked((uint)(int)data).ToString(CultureInfo.InvariantCulture)),
            RegistryValueKind.QWord => new RegData(RegKind.QWord, unchecked((ulong)(long)data).ToString(CultureInfo.InvariantCulture)),
            // Binary, and also REG_NONE / unusual types, which .NET returns as raw bytes.
            _ => new RegData(RegKind.Binary, data is byte[] bytes ? Convert.ToHexStringLower(bytes) : ""),
        };
    }

    public void WriteValue(RegValueRef value, RegData data)
    {
        using var baseKey = RegistryKey.OpenBaseKey(ToHive(value.Hive), ToView(value.View));
        using var key = baseKey.CreateSubKey(value.KeyPath, writable: true);
        var (obj, kind) = data.Kind switch
        {
            RegKind.String => ((object)data.Data, RegistryValueKind.String),
            RegKind.ExpandString => (data.Data, RegistryValueKind.ExpandString),
            RegKind.MultiString => (data.Data.Length == 0 ? Array.Empty<string>() : data.Data.Split('\0'), RegistryValueKind.MultiString),
            RegKind.DWord => (ParseDWord(data.Data), RegistryValueKind.DWord),
            RegKind.QWord => (ParseQWord(data.Data), RegistryValueKind.QWord),
            RegKind.Binary => (Convert.FromHexString(data.Data), RegistryValueKind.Binary),
            _ => throw new ArgumentOutOfRangeException(nameof(data), data.Kind, "Unknown registry value kind."),
        };
        key.SetValue(value.ValueName, obj, kind);
    }

    public void DeleteValue(RegValueRef value)
    {
        using var key = OpenKey(value.Hive, value.View, value.KeyPath, writable: true);
        key?.DeleteValue(value.ValueName, throwOnMissingValue: false);
    }

    /// <summary>Saves a .reg backup with reg.exe. Writes nothing when the key doesn't exist.</summary>
    public void ExportRegistryKey(RegHive hive, string keyPath, RegView view, string filePath)
    {
        using (var key = OpenKey(hive, view, keyPath, writable: false))
        {
            if (key is null)
            {
                return;
            }
        }

        var hiveShort = hive == RegHive.LocalMachine ? "HKLM" : "HKCU";
        var arguments = new List<string> { "export", $@"{hiveShort}\{keyPath}", filePath, "/y" };
        // Always name the view we read in, so the backup matches what OpenKey saw (Default means 64-bit here).
        var resolved = ToView(view);
        if (resolved == RegistryView.Registry64)
        {
            arguments.Add("/reg:64");
        }
        else if (resolved == RegistryView.Registry32)
        {
            arguments.Add("/reg:32");
        }

        var result = ProcessRunner.Run(ProcessRunner.SystemTool("reg.exe"), arguments);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"Couldn't back up {hiveShort}\\{keyPath}: {result.Output}");
        }
    }

    private static RegistryKey? OpenKey(RegHive hive, RegView view, string keyPath, bool writable)
    {
        using var baseKey = RegistryKey.OpenBaseKey(ToHive(hive), ToView(view));
        return baseKey.OpenSubKey(keyPath, writable);
    }

    private static RegistryHive ToHive(RegHive hive) =>
        hive == RegHive.LocalMachine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;

    /// <summary>Default means the native view: 64-bit on 64-bit Windows, even if this process were 32-bit.</summary>
    private static RegistryView ToView(RegView view) => view switch
    {
        RegView.Registry32 => RegistryView.Registry32,
        RegView.Registry64 => RegistryView.Registry64,
        _ => Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Default,
    };

    /// <summary>DWORD text is unsigned decimal; negative text is accepted too for robustness.</summary>
    private static int ParseDWord(string text) =>
        uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var u)
            ? unchecked((int)u)
            : int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);

    private static long ParseQWord(string text) =>
        ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var u)
            ? unchecked((long)u)
            : long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);

    // ---- Services ----

    public ServiceStartType GetServiceStartType(string serviceName)
    {
        using var key = OpenKey(RegHive.LocalMachine, RegView.Registry64, $@"{ServiceCollector.ServicesPath}\{serviceName}", writable: false);
        if (key?.GetValue("Start") is not int start)
        {
            return ServiceStartType.Unknown;
        }

        return ServiceStartTypes.FromRegistry(start, key.GetValue("DelayedAutostart") is 1);
    }

    public void SetServiceStartType(string serviceName, ServiceStartType startType)
    {
        var start = startType switch
        {
            ServiceStartType.Boot => "boot",
            ServiceStartType.System => "system",
            ServiceStartType.Automatic => "auto",
            ServiceStartType.AutomaticDelayed => "delayed-auto",
            ServiceStartType.Manual => "demand",
            ServiceStartType.Disabled => "disabled",
            _ => throw new ArgumentOutOfRangeException(nameof(startType), startType, "Can't set an unknown start type."),
        };

        // sc.exe wants "start=" and the value as two separate arguments.
        var result = ProcessRunner.Run(ProcessRunner.SystemTool("sc.exe"), ["config", serviceName, "start=", start]);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"Couldn't change the start type of service {serviceName}: {result.Output}");
        }
    }

    // ---- Scheduled tasks ----

    public bool? GetTaskEnabled(string taskPath)
    {
        var task = FindTask(taskPath);
        return task is null ? null : (bool)task.Enabled;
    }

    public void SetTaskEnabled(string taskPath, bool enabled)
    {
        var task = FindTask(taskPath) ?? throw new InvalidOperationException($"The scheduled task {taskPath} doesn't exist.");
        task.Enabled = enabled;
    }

    /// <summary>Saves the task's XML definition. Writes nothing when the task doesn't exist.</summary>
    public void ExportTask(string taskPath, string filePath)
    {
        var task = FindTask(taskPath);
        if (task is null)
        {
            return;
        }

        // The XML declares UTF-16, so it's written as UTF-16 to match.
        string xml = task.Xml;
        File.WriteAllText(filePath, xml, Encoding.Unicode);
    }

    /// <summary>Returns the registered task, or null when it or its folder doesn't exist.</summary>
    private static dynamic? FindTask(string taskPath)
    {
        var lastSlash = taskPath.LastIndexOf('\\');
        var folderPath = lastSlash <= 0 ? @"\" : taskPath[..lastSlash];
        var name = taskPath[(lastSlash + 1)..];
        try
        {
            return TaskSchedulerCom.Connect().GetFolder(folderPath).GetTask(name);
        }
        catch (Exception ex) when (IsNotFound(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// "Not found" can surface as a COMException, or as the FileNotFound/DirectoryNotFound exception the runtime maps
    /// those HRESULTs to, possibly wrapped by the dynamic binder.
    /// </summary>
    private static bool IsNotFound(Exception ex)
    {
        var inner = ex is System.Reflection.TargetInvocationException { InnerException: { } wrapped } ? wrapped : ex;
        return inner is FileNotFoundException or DirectoryNotFoundException
            || (inner is COMException && inner.HResult is FileNotFound or PathNotFound);
    }

    // ---- Firewall ----

    public bool? GetFirewallRuleEnabled(string ruleId)
    {
        using var key = OpenKey(RegHive.LocalMachine, RegView.Registry64, FirewallRuleCollector.RulesPath, writable: false);
        if (key?.GetValue(ruleId) is not string data)
        {
            return null;
        }

        return FirewallRuleCollector.IsActive(FirewallRuleCollector.Parse(data));
    }

    public void SetFirewallRuleEnabled(string ruleId, bool enabled)
    {
        // Going through the firewall service (not the registry) so the change takes effect immediately.
        var command = $"Set-NetFirewallRule -Name {ProcessRunner.PsQuote(ruleId)} -Enabled {(enabled ? "True" : "False")} -ErrorAction Stop";
        var result = ProcessRunner.RunPowerShell(command);
        if (result.ExitCode != 0)
        {
            var error = string.IsNullOrWhiteSpace(result.StdErr) ? result.Output : result.StdErr.Trim();
            throw new InvalidOperationException($"Couldn't change firewall rule {ruleId}: {error}");
        }
    }

    // ---- Environment ----

    public void BroadcastEnvironmentChange() =>
        NativeMethods.SendMessageTimeout(
            NativeMethods.HwndBroadcast, NativeMethods.WmSettingChange, 0, "Environment",
            NativeMethods.SmtoAbortIfHung, 5000, out _);

    // ---- Restore points ----

    public RestorePointResult CreateRestorePoint(string description)
    {
        ProcessRunner.Result result;
        try
        {
            result = ProcessRunner.RunPowerShell(
                $"Checkpoint-Computer -Description {ProcessRunner.PsQuote(description)} -RestorePointType 'MODIFY_SETTINGS' -ErrorAction Stop",
                TimeSpan.FromMinutes(10));
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return new RestorePointResult(false, $"Couldn't create a restore point: {ex.Message}");
        }

        var output = result.Output;
        // Checkpoint-Computer exits 0 but only warns when a restore point was made in the last 24 hours (1440 minutes).
        if (output.Contains("frequency", StringComparison.OrdinalIgnoreCase) || output.Contains("1440", StringComparison.Ordinal))
        {
            return new RestorePointResult(false,
                "No new restore point was made: Windows only allows one restore point every 24 hours by default, " +
                $"and one was already made recently. PowerShell said: {Shorten(output)}");
        }

        if (result.ExitCode == 0)
        {
            return new RestorePointResult(true, "Restore point created.");
        }

        string reason;
        if (!IsElevated)
        {
            reason = "Creating a restore point needs administrator rights, and the app isn't running as administrator.";
        }
        else if (output.Contains("disabled", StringComparison.OrdinalIgnoreCase)
            || output.Contains("turned off", StringComparison.OrdinalIgnoreCase)
            || output.Contains("0x80070422", StringComparison.OrdinalIgnoreCase))
        {
            reason = "System Restore looks to be turned off for drive C:. You can turn it on in System Properties > System Protection.";
        }
        else
        {
            reason = "Windows couldn't create a restore point.";
        }

        return new RestorePointResult(false, $"{reason} PowerShell said: {Shorten(output)}");
    }

    /// <summary>First few lines of tool output, so a message box stays readable.</summary>
    private static string Shorten(string output)
    {
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var text = string.Join(" ", lines.Take(6));
        return text.Length <= 600 ? text : text[..600] + "…";
    }

    private static class NativeMethods
    {
        public const nint HwndBroadcast = 0xffff;
        public const uint WmSettingChange = 0x001A;
        public const uint SmtoAbortIfHung = 0x0002;

        // LibraryImport would need AllowUnsafeBlocks in the project, so the classic DllImport is used.
#pragma warning disable SYSLIB1054
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern nint SendMessageTimeout(
            nint hWnd, uint msg, nuint wParam, string lParam, uint flags, uint timeoutMs, out nuint result);
#pragma warning restore SYSLIB1054
    }
}
