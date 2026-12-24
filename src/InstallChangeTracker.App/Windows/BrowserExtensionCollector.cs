using System.Text.Json;
using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Snapshots;
using Microsoft.Win32;

namespace InstallChangeTracker.App.Windows;

/// <summary>
/// Extensions in Chromium browsers (profile folders, registry-installed and policy force-installed) and in Firefox.
/// </summary>
public sealed class BrowserExtensionCollector : ISnapshotCollector
{
    private static readonly (string Browser, string UserDataPath)[] ChromiumBrowsers =
    [
        ("Chrome", @"Google\Chrome\User Data"),
        ("Edge", @"Microsoft\Edge\User Data"),
        ("Brave", @"BraveSoftware\Brave-Browser\User Data"),
        ("Vivaldi", @"Vivaldi\User Data"),
    ];

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public ItemCategory Category => ItemCategory.BrowserExtension;

    public void Collect(ICollectorSink sink, CancellationToken cancellationToken)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var (browser, userDataPath) in ChromiumBrowsers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CollectChromium(browser, Path.Combine(localAppData, userDataPath), sink, cancellationToken);
        }

        CollectRegistryExtensions(sink, cancellationToken);
        CollectPolicyExtensions(sink, cancellationToken);
        CollectFirefox(sink, cancellationToken);
    }

    // ---- Chromium profile folders ----

    private void CollectChromium(string browser, string userData, ICollectorSink sink, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(userData))
        {
            return;
        }

        string[] profiles;
        try
        {
            profiles = Directory.GetDirectories(userData)
                .Where(p => Path.GetFileName(p) is var n && (n == "Default" || n.StartsWith("Profile ", StringComparison.Ordinal)))
                .ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Problems.Report(sink, $"the {browser} profiles folder", ex);
            return;
        }

        foreach (var profileDir in profiles)
        {
            var extensionsDir = Path.Combine(profileDir, "Extensions");
            if (!Directory.Exists(extensionsDir))
            {
                continue;
            }

            var profile = Path.GetFileName(profileDir);
            string[] extensionDirs;
            try
            {
                extensionDirs = Directory.GetDirectories(extensionsDir);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Problems.Report(sink, $"the {browser} extensions of profile {profile}", ex);
                continue;
            }

            foreach (var extensionDir in extensionDirs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var id = Path.GetFileName(extensionDir);
                // Real extension ids are 32 letters a-p; this skips "Temp" and other housekeeping folders.
                if (!IsChromiumId(id))
                {
                    continue;
                }

                Problems.Try(sink, $"{browser} extension {id} in profile {profile}",
                    () => AddChromiumExtension(browser, profile, id, extensionDir, sink));
            }
        }
    }

    private void AddChromiumExtension(string browser, string profile, string id, string extensionDir, ICollectorSink sink)
    {
        var versionDir = Directory.GetDirectories(extensionDir)
            .Where(d => File.Exists(Path.Combine(d, "manifest.json")))
            .OrderBy(d => ParseVersionFolder(Path.GetFileName(d)))
            .LastOrDefault();
        if (versionDir is null)
        {
            return;
        }

        string name = id;
        string version = Path.GetFileName(versionDir);
        try
        {
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(versionDir, "manifest.json")), JsonOptions);
            var rootElement = manifest.RootElement;
            version = GetString(rootElement, "version") ?? version;
            name = ResolveName(versionDir, GetString(rootElement, "name"), GetString(rootElement, "default_locale")) ?? id;
        }
        catch (JsonException ex)
        {
            sink.Problem($"The {browser} extension {id} in profile {profile} has an unreadable manifest: {ex.Message}");
        }

        sink.Add(Items.New(Category, $"{browser}|{profile}|{id}", name)
            .Set("Browser", browser)
            .Set("Profile", profile)
            .Set(Props.Version, version)
            .Set("Extension Id", id));
    }

    /// <summary>Resolves "__MSG_key__" names through _locales\{locale}\messages.json; returns other names as-is.</summary>
    private static string? ResolveName(string versionDir, string? name, string? defaultLocale)
    {
        if (name is null || !name.StartsWith("__MSG_", StringComparison.Ordinal) || !name.EndsWith("__", StringComparison.Ordinal))
        {
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }

        var messageKey = name["__MSG_".Length..^2];
        foreach (var locale in new[] { defaultLocale, "en", "en_US" }.Where(l => !string.IsNullOrEmpty(l)).Distinct())
        {
            var messagesFile = Path.Combine(versionDir, "_locales", locale!, "messages.json");
            if (!File.Exists(messagesFile))
            {
                continue;
            }

            try
            {
                using var messages = JsonDocument.Parse(File.ReadAllText(messagesFile), JsonOptions);
                if (messages.RootElement.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                foreach (var property in messages.RootElement.EnumerateObject())
                {
                    if (property.Name.Equals(messageKey, StringComparison.OrdinalIgnoreCase)
                        && GetString(property.Value, "message") is { Length: > 0 } message)
                    {
                        return message;
                    }
                }
            }
            catch (JsonException)
            {
                // A broken translation file just means we show the id instead.
            }
        }

        return null;
    }

    /// <summary>Sort key for version folders like "1.60.2_0".</summary>
    private static (Version Version, int Suffix, string Raw) ParseVersionFolder(string folder)
    {
        var underscore = folder.LastIndexOf('_');
        var versionText = underscore > 0 ? folder[..underscore] : folder;
        var suffix = underscore > 0 && int.TryParse(folder[(underscore + 1)..], out var s) ? s : 0;
        return (Version.TryParse(versionText, out var v) ? v : new Version(0, 0), suffix, folder);
    }

    private static bool IsChromiumId(string id) => id.Length == 32 && id.All(c => c is >= 'a' and <= 'p');

    // ---- Chromium registry and policy installs ----

    private void CollectRegistryExtensions(ICollectorSink sink, CancellationToken cancellationToken)
    {
        var sources = new List<(string Browser, RegistryHive Hive, RegistryView View, string HiveLabel, string Path)>
        {
            ("Chrome", RegistryHive.LocalMachine, RegistryView.Registry64, "HKLM", @"SOFTWARE\Google\Chrome\Extensions"),
            ("Edge", RegistryHive.LocalMachine, RegistryView.Registry64, "HKLM", @"SOFTWARE\Microsoft\Edge\Extensions"),
            ("Chrome", RegistryHive.CurrentUser, RegistryView.Default, "HKCU", @"Software\Google\Chrome\Extensions"),
        };
        if (Reg.Has32BitView)
        {
            // Labelled HKLM32 so the same id in both views gets two distinct keys.
            sources.Add(("Chrome", RegistryHive.LocalMachine, RegistryView.Registry32, "HKLM32", @"SOFTWARE\Google\Chrome\Extensions"));
            sources.Add(("Edge", RegistryHive.LocalMachine, RegistryView.Registry32, "HKLM32", @"SOFTWARE\Microsoft\Edge\Extensions"));
        }

        foreach (var (browser, hive, view, hiveLabel, path) in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var key = Reg.Open(hive, view, path, sink);
            if (key is null)
            {
                continue;
            }

            var location = $@"{Reg.HiveShort(hive)}\{path}{(view == RegistryView.Registry32 ? " (32-bit)" : "")}";
            foreach (var id in Reg.SubKeyNames(key, sink))
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var extension = Reg.OpenSub(key, id, sink);
                sink.Add(Items.New(Category, $"{browser}|registry|{hiveLabel}|{id}", id)
                    .Set("Browser", browser)
                    .Set("Extension Id", id)
                    .Set(Props.Location, location)
                    .Set("Update Url", Reg.Text(extension, "update_url"))
                    .Set(Props.Version, Reg.Text(extension, "version")));
            }
        }
    }

    private void CollectPolicyExtensions(ICollectorSink sink, CancellationToken cancellationToken)
    {
        (string Browser, string Path)[] policies =
        [
            ("Chrome", @"SOFTWARE\Policies\Google\Chrome\ExtensionInstallForcelist"),
            ("Edge", @"SOFTWARE\Policies\Microsoft\Edge\ExtensionInstallForcelist"),
        ];

        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            foreach (var (browser, path) in policies)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var key = Reg.Open(hive, RegistryView.Registry64, path, sink);
                if (key is null)
                {
                    continue;
                }

                var hiveShort = Reg.HiveShort(hive);
                foreach (var valueName in Reg.ValueNames(key, sink))
                {
                    var data = Reg.Text(key, valueName);
                    if (string.IsNullOrWhiteSpace(data))
                    {
                        continue;
                    }

                    // Entries look like "<id>;<update url>".
                    var semicolon = data.IndexOf(';');
                    var id = semicolon >= 0 ? data[..semicolon] : data;
                    sink.Add(Items.New(Category, $"{browser}|policy|{hiveShort}|{data}", id)
                        .Set("Browser", browser)
                        .Set("Extension Id", id)
                        .Set(Props.Location, $@"{hiveShort}\{path}")
                        .Set("Update Url", semicolon >= 0 ? data[(semicolon + 1)..] : null));
                }
            }
        }
    }

    // ---- Firefox ----

    private void CollectFirefox(ICollectorSink sink, CancellationToken cancellationToken)
    {
        var profilesDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mozilla", "Firefox", "Profiles");
        if (!Directory.Exists(profilesDir))
        {
            return;
        }

        string[] profiles;
        try
        {
            profiles = Directory.GetDirectories(profilesDir);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Problems.Report(sink, "the Firefox profiles folder", ex);
            return;
        }

        foreach (var profileDir in profiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = Path.Combine(profileDir, "extensions.json");
            if (File.Exists(file))
            {
                var profile = Path.GetFileName(profileDir);
                Problems.Try(sink, $"the Firefox extensions of profile {profile}",
                    () => AddFirefoxProfile(profile, file, sink, cancellationToken));
            }
        }
    }

    private void AddFirefoxProfile(string profile, string file, ICollectorSink sink, CancellationToken cancellationToken)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(File.ReadAllText(file), JsonOptions);
        }
        catch (JsonException ex)
        {
            sink.Problem($"The Firefox extensions list of profile {profile} is unreadable: {ex.Message}");
            return;
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("addons", out var addons)
                || addons.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var addon in addons.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var id = GetString(addon, "id");
                var location = GetString(addon, "location");
                if (string.IsNullOrEmpty(id) || location is "app-builtin" or "app-system-defaults")
                {
                    continue;
                }

                string? name = null;
                if (addon.TryGetProperty("defaultLocale", out var defaultLocale))
                {
                    name = GetString(defaultLocale, "name");
                }

                bool? active = addon.ValueKind == JsonValueKind.Object
                    && addon.TryGetProperty("active", out var activeElement)
                    && activeElement.ValueKind is JsonValueKind.True or JsonValueKind.False
                        ? activeElement.GetBoolean()
                        : null;

                sink.Add(Items.New(Category, $"Firefox|{profile}|{id}", string.IsNullOrWhiteSpace(name) ? id : name)
                    .Set("Browser", "Firefox")
                    .Set("Profile", profile)
                    .Set(Props.Version, GetString(addon, "version"))
                    .Set("Extension Id", id)
                    .Set(Props.Enabled, active is { } a ? Items.Bool(a) : null));
            }
        }
    }

    private static string? GetString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
