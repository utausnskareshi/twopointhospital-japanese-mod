using Microsoft.Win32;

namespace TPHJapanesePatcher.Core;

/// <summary>Reads a text from the registry. Returns null if it is not there.</summary>
internal delegate string? RegistryValue(RegistryHive hive, RegistryView view, string subKey, string name);

/// <summary>Reads registry values, treating every error as "not there".</summary>
internal static class RegistryReader
{
    public static string? ReadString(RegistryHive hive, RegistryView view, string subKey, string name)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var key = root.OpenSubKey(subKey);
            return key?.GetValue(name) as string;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>InstallLocation of an entry in the Windows "Installed apps" list (per user and per machine).</summary>
    public static IEnumerable<string> ReadUninstallLocations(RegistryValue registry, string entryName)
    {
        foreach (var (hive, view) in new[]
                 {
                     (RegistryHive.CurrentUser, RegistryView.Default),
                     (RegistryHive.LocalMachine, RegistryView.Registry64),
                     (RegistryHive.LocalMachine, RegistryView.Registry32),
                 })
        {
            var location = registry(hive, view, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + entryName, "InstallLocation");
            if (!string.IsNullOrWhiteSpace(location)) yield return location;
        }
    }
}
