using Microsoft.Win32;

namespace MelvorLauncher;

internal static class SteamLibraries
{
    internal static IReadOnlyList<string> FindMelvorExecutables()
    {
        try
        {
            string? install = ReadInstallDirectory();
            if (string.IsNullOrEmpty(install))
            {
                return Array.Empty<string>();
            }

            var found = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string library in ReadLibraryDirectories(install))
            {
                CollectExecutables(library, found);
            }

            return found.ToArray();
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }

    internal static string? AppIdForExecutable(string exePath)
    {
        try
        {
            if (!TryParseLibraryExecutable(exePath, out string libraryDir, out string installDirName))
            {
                return null;
            }

            string? install = ReadInstallDirectory();
            if (string.IsNullOrEmpty(install))
            {
                return null;
            }

            foreach (string library in ReadLibraryDirectories(install))
            {
                if (!SameDirectory(library, libraryDir))
                {
                    continue;
                }

                return ReadMatchingAppId(library, installDirName);
            }

            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static string? SteamExecutable()
    {
        try
        {
            string? install = ReadInstallDirectory();
            if (string.IsNullOrEmpty(install))
            {
                return null;
            }

            return Path.Combine(install, "steam.exe");
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? ReadInstallDirectory()
    {
        return FirstNonEmpty(
            ReadRegistryString(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
            ReadRegistryString(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
            ReadRegistryString(Registry.LocalMachine, @"Software\Valve\Steam", "InstallPath"));
    }

    private static string? FirstNonEmpty(params string?[] candidates)
    {
        foreach (string? candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string? ReadRegistryString(RegistryKey hive, string subKey, string name)
    {
        try
        {
            using RegistryKey? key = hive.OpenSubKey(subKey);
            if (key?.GetValue(name) is not string value || string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            return Path.GetFullPath(value);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static IEnumerable<string> ReadLibraryDirectories(string install)
    {
        string? file = LibraryFile(install);
        if (file == null)
        {
            yield break;
        }

        string text;
        try
        {
            text = File.ReadAllText(file);
        }
        catch (Exception)
        {
            yield break;
        }

        foreach (string line in text.Split('\n'))
        {
            string? path = ExtractPath(line);
            if (!string.IsNullOrWhiteSpace(path))
            {
                yield return path;
            }
        }
    }

    private static string? LibraryFile(string install)
    {
        try
        {
            string primary = Path.Combine(install, "steamapps", "libraryfolders.vdf");
            if (File.Exists(primary))
            {
                return primary;
            }

            string fallback = Path.Combine(install, "config", "libraryfolders.vdf");
            if (File.Exists(fallback))
            {
                return fallback;
            }
        }
        catch (Exception)
        {
        }

        return null;
    }

    private static string? ExtractPath(string line)
    {
        return QuotedValue(line, "path");
    }

    private static string? QuotedValue(string line, string key)
    {
        string token = "\"" + key + "\"";
        int keyAt = line.IndexOf(token, StringComparison.Ordinal);
        if (keyAt < 0)
        {
            return null;
        }

        int valueAt = line.IndexOf('"', keyAt + token.Length);
        if (valueAt < 0)
        {
            return null;
        }

        int end = line.IndexOf('"', valueAt + 1);
        if (end < 0)
        {
            return null;
        }

        string raw = line.Substring(valueAt + 1, end - valueAt - 1);
        return raw.Replace(@"\\", @"\", StringComparison.Ordinal);
    }

    private static void CollectExecutables(string library, SortedSet<string> found)
    {
        IEnumerable<string> children;
        try
        {
            string common = Path.Combine(Path.GetFullPath(library), "steamapps", "common");
            children = Directory.EnumerateDirectories(common);
        }
        catch (Exception)
        {
            return;
        }

        try
        {
            foreach (string child in children)
            {
                TryAddExecutable(child, found);
            }
        }
        catch (Exception)
        {
        }
    }

    private static void TryAddExecutable(string directory, SortedSet<string> found)
    {
        try
        {
            string exe = Path.Combine(directory, "Melvor2.exe");
            if (File.Exists(exe))
            {
                found.Add(Path.GetFullPath(exe));
            }
        }
        catch (Exception)
        {
        }
    }

    private static bool TryParseLibraryExecutable(string exePath, out string libraryDir, out string installDirName)
    {
        libraryDir = "";
        installDirName = "";
        string full = Path.GetFullPath(exePath);
        string? gameDir = Path.GetDirectoryName(full);
        string? commonDir = gameDir == null ? null : Path.GetDirectoryName(gameDir);
        string? steamappsDir = commonDir == null ? null : Path.GetDirectoryName(commonDir);
        string? library = steamappsDir == null ? null : Path.GetDirectoryName(steamappsDir);
        if (library == null || gameDir == null || commonDir == null || steamappsDir == null)
        {
            return false;
        }

        if (!SameFileName(full, "Melvor2.exe")
            || !SameFileName(commonDir, "common")
            || !SameFileName(steamappsDir, "steamapps"))
        {
            return false;
        }

        installDirName = Path.GetFileName(gameDir);
        if (installDirName.Length == 0)
        {
            return false;
        }

        libraryDir = library;
        return true;
    }

    private static string? ReadMatchingAppId(string library, string installDirName)
    {
        string steamapps = Path.Combine(Path.GetFullPath(library), "steamapps");
        string[] manifests = Directory.GetFiles(steamapps, "appmanifest_*.acf");
        string? found = null;
        foreach (string manifest in manifests)
        {
            if (!TryReadInstallAppId(manifest, installDirName, out string? appId))
            {
                continue;
            }

            if (appId == null || found != null)
            {
                return null;
            }

            found = appId;
        }

        return found;
    }

    private static bool TryReadInstallAppId(string manifest, string installDirName, out string? appId)
    {
        appId = null;
        string? installDir = null;
        string? readAppId = null;
        foreach (string line in File.ReadAllLines(manifest))
        {
            installDir ??= QuotedValue(line, "installdir");
            readAppId ??= QuotedValue(line, "appid");
        }

        if (!string.Equals(installDir, installDirName, StringComparison.Ordinal))
        {
            return false;
        }

        appId = string.IsNullOrEmpty(readAppId) ? null : readAppId;
        return true;
    }

    private static bool SameDirectory(string left, string right)
    {
        return string.Equals(NormalizeDirectory(left), NormalizeDirectory(right), StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeDirectory(string path)
    {
        return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static bool SameFileName(string path, string name)
    {
        return string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase);
    }
}
