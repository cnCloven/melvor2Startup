namespace ActiveActionQueue;

public sealed record GameLocation(string? ExePath, string? Reason)
{
    public bool IsUnique => !string.IsNullOrEmpty(ExePath);

    public string? ModDirectory =>
        ExePath == null ? null : Path.Combine(Path.GetDirectoryName(ExePath)!, "mods", "ActiveActionQueue");
}

public static class GameInstalls
{
    public static GameLocation Locate(string baseDirectory, IEnumerable<string> steamExecutables)
    {
        var found = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var walked = WalkUp(baseDirectory);
        if (walked != null)
            found.Add(walked);
        foreach (var exe in steamExecutables)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
                    found.Add(Path.GetFullPath(exe));
            }
            catch (Exception)
            {
            }
        }

        if (found.Count == 0)
            return new GameLocation(null, "找不到 Melvor2.exe");
        if (found.Count > 1)
            return new GameLocation(null, "找到多份 Melvor2.exe");
        return new GameLocation(found.First(), null);
    }

    public static string? WalkUp(string baseDirectory)
    {
        DirectoryInfo? dir;
        try
        {
            dir = new DirectoryInfo(baseDirectory);
        }
        catch (Exception)
        {
            return null;
        }

        while (dir != null)
        {
            var nested = Path.Combine(dir.FullName, "install", "Melvor2.exe");
            if (File.Exists(nested))
                return Path.GetFullPath(nested);
            var beside = Path.Combine(dir.FullName, "Melvor2.exe");
            if (File.Exists(beside))
                return Path.GetFullPath(beside);
            dir = dir.Parent;
        }

        return null;
    }
}

public sealed record QueueUiState(bool AddEnabled, bool MoveEnabled, bool PauseEnabled, bool ContinueEnabled, string Reason)
{
    public static QueueUiState Create(GameLocation location, bool catalogExists, bool hasSelection, bool canMove)
    {
        if (!location.IsUnique)
            return new QueueUiState(false, false, false, false, location.Reason ?? "找不到 Melvor2.exe");
        var reason = catalogExists ? "" : "游戏还没报出动作";
        return new QueueUiState(catalogExists && hasSelection, canMove, true, true, reason);
    }
}
