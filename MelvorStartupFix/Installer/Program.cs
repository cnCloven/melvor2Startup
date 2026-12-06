using System.Reflection;

namespace MelvorStartupFix.Installer;

internal static class Program
{
    const string PluginDirName = "data_MelvorStartupFix_windows_x86_64";
    const string OverrideCfg = "[dotnet]\n\nproject/assembly_name=\"MelvorStartupFix\"\n";
    const string ResourcePrefix = "plugin/";

    static readonly string[] LegacyDirs = { "data_MelvorLoader_windows_x86_64", "mods" };
    static readonly string[] LegacyFiles = { "MelvorLoader.log" };

    static int Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.WriteLine("Melvor Idle 2 启动修复安装程序");
        Console.WriteLine();

        var gameDir = AppContext.BaseDirectory;
        if (!File.Exists(Path.Combine(gameDir, "Melvor2.exe")))
        {
            Console.WriteLine("错误：没找到 Melvor2.exe。请把本程序放到游戏本体目录（Melvor2.exe 旁边）再运行。");
            return 1;
        }

        Console.WriteLine("游戏目录: " + gameDir);

        var pluginDir = Path.Combine(gameDir, PluginDirName);
        try
        {
            Directory.CreateDirectory(pluginDir);
            var written = 0;
            foreach (var name in Assembly.GetExecutingAssembly().GetManifestResourceNames())
            {
                if (!name.StartsWith(ResourcePrefix, StringComparison.Ordinal))
                    continue;
                var relative = name.Substring(ResourcePrefix.Length).Replace('/', Path.DirectorySeparatorChar);
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
                if (stream == null)
                    continue;
                var target = Path.Combine(pluginDir, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var output = File.Create(target);
                stream.CopyTo(output);
                written++;
            }

            Console.WriteLine("已安装修复组件（" + written + " 个文件）到 " + PluginDirName);
        }
        catch (Exception ex)
        {
            Console.WriteLine("错误：安装失败 " + ex.GetType().Name);
            return 2;
        }

        try
        {
            File.WriteAllText(Path.Combine(gameDir, "override.cfg"), OverrideCfg);
            Console.WriteLine("已写入 override.cfg");
        }
        catch (Exception ex)
        {
            Console.WriteLine("错误：写 override.cfg 失败 " + ex.GetType().Name);
            return 2;
        }

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        foreach (var dir in LegacyDirs)
        {
            var source = Path.Combine(gameDir, dir);
            if (!Directory.Exists(source))
                continue;
            try
            {
                Directory.Move(source, source + ".bak-" + stamp);
                Console.WriteLine("已移走旧目录 " + dir + " -> " + dir + ".bak-" + stamp);
            }
            catch (Exception ex)
            {
                Console.WriteLine("警告：移走 " + dir + " 失败 " + ex.GetType().Name);
            }
        }

        foreach (var file in LegacyFiles)
        {
            var source = Path.Combine(gameDir, file);
            if (!File.Exists(source))
                continue;
            try
            {
                File.Move(source, source + ".bak-" + stamp);
                Console.WriteLine("已移走旧文件 " + file);
            }
            catch (Exception ex)
            {
                Console.WriteLine("警告：移走 " + file + " 失败 " + ex.GetType().Name);
            }
        }

        Console.WriteLine();
        Console.WriteLine("完成：修复已安装，下次启动游戏生效。");
        return 0;
    }
}
