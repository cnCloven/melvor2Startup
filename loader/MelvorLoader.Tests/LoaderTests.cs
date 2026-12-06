using MelvorLoader;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace MelvorLoader.Tests;

public sealed class LoaderTests
{
    [Fact]
    public void LayoutMismatch_ReturnsZero_WritesNoLog()
    {
        var root = Directory.CreateTempSubdirectory("melvor-layout");
        try
        {
            var loaderDir = Path.Combine(root.FullName, "data_MelvorLoader_windows_x86_64");
            Directory.CreateDirectory(loaderDir);
            var result = Loader.Run(loaderDir, 0, 0, 0, 0);
            Assert.Equal(0, result);
            Assert.Empty(Directory.EnumerateFiles(root.FullName, "MelvorLoader.log", SearchOption.AllDirectories));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void Forward_AppendsLoaderLine_AndSkipsModsWhenGameReturnsZero()
    {
        var root = Directory.CreateTempSubdirectory("melvor-forward");
        try
        {
            var gameData = Path.Combine(root.FullName, "data_GamesByMalcs.Melvor2_windows_x86_64");
            Directory.CreateDirectory(gameData);
            File.Copy(Fixture("FakeGame.dll"), Path.Combine(gameData, "GamesByMalcs.Melvor2.dll"));
            File.WriteAllBytes(Path.Combine(root.FullName, "Melvor2.exe"), []);
            var loaderDir = Path.Combine(root.FullName, "data_MelvorLoader_windows_x86_64");
            Directory.CreateDirectory(loaderDir);
            File.WriteAllText(Path.Combine(root.FullName, "MelvorLoader.log"), "旧行" + Environment.NewLine);

            var marker = Path.Combine(root.FullName, "marker.txt");
            var mods = Path.Combine(root.FullName, "mods", "MarkerMod");
            Directory.CreateDirectory(mods);
            File.Copy(Fixture("MarkerMod.dll"), Path.Combine(mods, "MarkerMod.dll"));
            Environment.SetEnvironmentVariable("MELVOR_LOADER_MARKER", marker);
            try
            {
                var failed = Loader.Run(loaderDir, 0, 0, 0, -1);
                Assert.Equal(0, failed);
                Assert.False(File.Exists(marker));

                var ok = Loader.Run(loaderDir, 0, 0, 0, 3);
                Assert.Equal(1, ok);
                Assert.Equal("loaded", File.ReadAllText(marker));
            }
            finally
            {
                Environment.SetEnvironmentVariable("MELVOR_LOADER_MARKER", null);
            }

            var log = File.ReadAllText(Path.Combine(root.FullName, "MelvorLoader.log"));
            Assert.StartsWith("旧行", log);
            Assert.Contains("加载器已运行", log);
            var called = AppDomain.CurrentDomain.GetAssemblies()
                .Single(assembly => assembly.GetName().Name == "FakeGame")
                .GetType("GodotPlugins.Game.Main")!
                .GetField("Called")!
                .GetValue(null);
            Assert.Equal(45, called);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void Mods_MarkerWritten_BadDllLogged_DoesNotEscape()
    {
        var root = Directory.CreateTempSubdirectory("melvor-mods");
        try
        {
            var mods = Path.Combine(root.FullName, "mods");
            Directory.CreateDirectory(mods);
            File.WriteAllBytes(Path.Combine(mods, "not-an-assembly.dll"), [1, 2, 3, 4]);
            var nested = Path.Combine(mods, "MarkerMod", "nested");
            Directory.CreateDirectory(nested);
            File.WriteAllBytes(Path.Combine(nested, "nope.dll"), [9, 9, 9]);
            var markerDir = Path.Combine(mods, "MarkerMod");
            File.Copy(Fixture("MarkerMod.dll"), Path.Combine(markerDir, "MarkerMod.dll"));
            var marker = Path.Combine(root.FullName, "marker.txt");
            Environment.SetEnvironmentVariable("MELVOR_LOADER_MARKER", marker);
            try
            {
                Loader.LoadMods(root.FullName);
            }
            finally
            {
                Environment.SetEnvironmentVariable("MELVOR_LOADER_MARKER", null);
            }

            Assert.True(File.Exists(marker));
            var log = File.ReadAllText(Path.Combine(root.FullName, "MelvorLoader.log"));
            Assert.Contains("not-an-assembly.dll", log);
            Assert.Contains("加载失败", log);
            Assert.DoesNotContain("nope.dll", log);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void ExampleMod_OnLoad_AppendsItsLine()
    {
        var log = Path.Combine(AppContext.BaseDirectory, "ExampleMod.log");
        if (File.Exists(log))
            File.Delete(log);
        new ExampleMod.ExampleMod().OnLoad();
        var text = File.ReadAllText(log);
        Assert.Contains("示例 mod 已加载", text);
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "loader", "ExampleMod", "ExampleMod.cs"));
        Assert.DoesNotContain("开始", source);
        Assert.DoesNotContain("停止", source);
        Assert.DoesNotContain("售卖", source);
    }

    static void TryDelete(DirectoryInfo root)
    {
        try
        {
            root.Delete(true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    static string Fixture(string fileName)
    {
        var path = Path.Combine(AppContext.BaseDirectory, fileName);
        Assert.True(File.Exists(path), path);
        return path;
    }

    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "MelvorLauncher.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir.FullName;
    }
}
