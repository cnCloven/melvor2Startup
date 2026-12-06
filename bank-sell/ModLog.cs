namespace BankBulkSell;

public sealed class ModLog
{
    readonly string _path;

    public ModLog(string path) => _path = path;

    public void Line(string text)
    {
        try
        {
            File.AppendAllText(_path, text + Environment.NewLine);
        }
        catch (Exception)
        {
        }
    }
}

public static class GameDll
{
    public static string? BesideMods(string modDirectory)
    {
        var mods = Path.GetDirectoryName(modDirectory);
        var game = mods == null ? null : Path.GetDirectoryName(mods);
        if (game == null)
            return null;
        var dll = Path.Combine(game, "data_GamesByMalcs.Melvor2_windows_x86_64", "GamesByMalcs.Melvor2.dll");
        return File.Exists(dll) ? dll : null;
    }
}
