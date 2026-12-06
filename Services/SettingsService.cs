using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using LiquidDock.Models;

namespace LiquidDock.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _settingsPath;

    public DockSettings Current { get; private set; }
    public event Action? SettingsChanged;

    public SettingsService()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LiquidDock");
        Directory.CreateDirectory(dir);
        _settingsPath = Path.Combine(dir, "settings.json");

        Current = LoadOrCreate();
    }

    private DockSettings LoadOrCreate()
    {
        DockSettings? loaded = null;
        if (File.Exists(_settingsPath))
        {
            try
            {
                string json = File.ReadAllText(_settingsPath);
                loaded = JsonSerializer.Deserialize<DockSettings>(json, JsonOptions);
            }
            catch
            {
                loaded = null;
            }
        }

        loaded ??= new DockSettings();

        if (!loaded.HasImportedWindowsPinned)
        {
            loaded.PinnedApps = DiscoverWindowsTaskbarPinnedApps();
            loaded.HasImportedWindowsPinned = true;
            loaded.HideBatteryIndicators = !SystemStatsService.HasSystemBattery();
            loaded.AutoHideWindowsTaskbar = true;
            loaded.SettingsVersion = 5;
            SaveInternal(loaded);
        }
        else if (loaded.SettingsVersion < 5)
        {
            loaded.SettingsVersion = 5;
            loaded.AutoHideWindowsTaskbar = true;
            SaveInternal(loaded);
        }

        // Sync startup setting state from registry
        loaded.StartWithWindows = StartupService.IsStartupEnabled();
        return loaded;
    }

    public static List<PinnedAppEntry> DiscoverWindowsTaskbarPinnedApps()
    {
        var entries = new List<PinnedAppEntry>();
        string pinnedDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

        if (!Directory.Exists(pinnedDir))
        {
            return GetDefaultFallbackApps();
        }

        try
        {
            var lnkFiles = Directory.GetFiles(pinnedDir, "*.lnk", SearchOption.TopDirectoryOnly)
                .OrderBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Put File Explorer and browsers nicely near the front like macOS Finder + Safari/Chrome
            var prioritized = new List<string>();
            string? explorer = lnkFiles.FirstOrDefault(f =>
                Path.GetFileNameWithoutExtension(f).Contains("File Explorer", StringComparison.OrdinalIgnoreCase));
            if (explorer != null)
            {
                prioritized.Add(explorer);
                lnkFiles.Remove(explorer);
            }

            string? browser = lnkFiles.FirstOrDefault(f =>
            {
                string n = Path.GetFileNameWithoutExtension(f);
                return n.Contains("Chrome", StringComparison.OrdinalIgnoreCase)
                    || n.Contains("Edge", StringComparison.OrdinalIgnoreCase)
                    || n.Contains("Firefox", StringComparison.OrdinalIgnoreCase)
                    || n.Contains("Brave", StringComparison.OrdinalIgnoreCase);
            });
            if (browser != null)
            {
                prioritized.Add(browser);
                lnkFiles.Remove(browser);
            }

            prioritized.AddRange(lnkFiles);

            foreach (string lnk in prioritized)
            {
                string name = Path.GetFileNameWithoutExtension(lnk);
                var details = ShellIconService.ResolveShortcut(lnk);
                entries.Add(new PinnedAppEntry
                {
                    Id = $"pin:{name.ToLowerInvariant()}",
                    Name = name,
                    ShortcutPath = lnk,
                    TargetPath = details.TargetPath,
                    Arguments = details.Arguments,
                    AppUserModelId = details.AppUserModelId
                });
            }
        }
        catch
        {
            // Fallback below
        }

        return entries.Count > 0 ? entries : GetDefaultFallbackApps();
    }

    private static List<PinnedAppEntry> GetDefaultFallbackApps()
    {
        return new List<PinnedAppEntry>
        {
            new()
            {
                Id = "pin:explorer",
                Name = "File Explorer",
                TargetPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")
            }
        };
    }

    public void ReimportWindowsPinnedApps()
    {
        Current.PinnedApps = DiscoverWindowsTaskbarPinnedApps();
        Current.HasImportedWindowsPinned = true;
        Save();
    }

    public void Save()
    {
        SaveInternal(Current);
        SettingsChanged?.Invoke();
    }

    public void NotifyLiveChange()
    {
        SaveInternal(Current);
        SettingsChanged?.Invoke();
    }

    private void SaveInternal(DockSettings settings)
    {
        try
        {
            string json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(_settingsPath, json);
        }
        catch
        {
            // Ignore write errors
        }
    }
}
