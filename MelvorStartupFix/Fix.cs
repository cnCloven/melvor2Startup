using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace MelvorStartupFix;

public static class Fix
{
    const string ExportName = "godotsharp_game_main_init";
    const int FindIntervalStartup = 600;
    const int FindIntervalAfterLoad = 30;

    static readonly List<string> ProbeDirs = new();
    static string? _logPath;
    static object? _game;
    static int _frame;
    static bool _saveWasLoaded;
    static string? _lastState;

    static Fix()
    {
        AssemblyLoadContext.Default.Resolving += ResolveDependency;
    }

    internal static byte Run(string pluginDirectory, nint godotDllHandle, nint outManagedCallbacks, nint unmanagedCallbacks, int unmanagedCallbacksSize)
    {
        if (!TryGameLayout(pluginDirectory, out var gameDir, out var gameDll))
            return 0;
        _logPath = Path.Combine(gameDir, "MelvorStartupFix.log");
        AddProbe(Path.GetDirectoryName(gameDll));
        byte result;
        try
        {
            result = CallGame(gameDll, godotDllHandle, outManagedCallbacks, unmanagedCallbacks, unmanagedCallbacksSize);
        }
        catch (Exception ex)
        {
            Log("游戏初始化失败 " + ex.GetType().Name);
            return 0;
        }

        if (result == 0)
            return 0;

        var thread = new System.Threading.Thread(() =>
        {
            System.Threading.Thread.Sleep(8000);
            try
            {
                if (!HookFrame())
                {
                    Log("没有帧回调，停止");
                    return;
                }
                Log("已挂上帧回调");
            }
            catch (Exception ex)
            {
                Log(ex.GetType().Name + " 失败");
            }
        })
        {
            IsBackground = true,
        };
        thread.Start();
        return result;
    }

    static bool TryGameLayout(string pluginDirectory, out string gameDir, out string gameDll)
    {
        gameDir = "";
        gameDll = "";
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(pluginDirectory));
        var parent = Directory.GetParent(full);
        if (parent == null)
            return false;
        gameDir = parent.FullName;
        gameDll = Path.Combine(gameDir, "data_GamesByMalcs.Melvor2_windows_x86_64", "GamesByMalcs.Melvor2.dll");
        return File.Exists(Path.Combine(gameDir, "Melvor2.exe")) && File.Exists(gameDll);
    }

    // 游戏程序集没有 PE 导出表，GetExport 找不到这个名字。改从托管方法上的同名入口取函数指针。
    static byte CallGame(string gameDll, nint godotDllHandle, nint outManagedCallbacks, nint unmanagedCallbacks, int unmanagedCallbacksSize)
    {
        nint handle = 0;
        try
        {
            handle = NativeLibrary.Load(gameDll);
            var export = NativeLibrary.GetExport(handle, ExportName);
            if (export == 0)
                throw new EntryPointNotFoundException(ExportName);
            var native = Marshal.GetDelegateForFunctionPointer<GameInit>(export);
            return native(godotDllHandle, outManagedCallbacks, unmanagedCallbacks, unmanagedCallbacksSize);
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException)
        {
            if (handle != 0)
                NativeLibrary.Free(handle);
        }

        AddProbe(Path.GetDirectoryName(Path.GetFullPath(gameDll)));
        var assembly = LoadAssembly(gameDll);
        var method = FindExport(assembly) ?? throw new EntryPointNotFoundException(ExportName);
        RuntimeHelpers.PrepareMethod(method.MethodHandle);
        var pointer = method.MethodHandle.GetFunctionPointer();
        if (pointer == 0)
            throw new InvalidOperationException("null function pointer");
        var managed = Marshal.GetDelegateForFunctionPointer<GameInit>(pointer);
        return managed(godotDllHandle, outManagedCallbacks, unmanagedCallbacks, unmanagedCallbacksSize);
    }

    static void AddProbe(string? dir)
    {
        if (string.IsNullOrEmpty(dir))
            return;
        var full = Path.GetFullPath(dir);
        lock (ProbeDirs)
        {
            if (ProbeDirs.Exists(existing => string.Equals(existing, full, StringComparison.OrdinalIgnoreCase)))
                return;
            ProbeDirs.Add(full);
        }
    }

    static Assembly LoadAssembly(string path)
    {
        var full = Path.GetFullPath(path);
        try
        {
            return AssemblyLoadContext.Default.LoadFromAssemblyPath(full);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FileLoadException)
        {
            var found = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(assembly =>
                string.Equals(assembly.Location, full, StringComparison.OrdinalIgnoreCase)
                || string.Equals(assembly.GetName().Name, AssemblyName.GetAssemblyName(full).Name, StringComparison.Ordinal));
            if (found != null)
                return found;
            throw;
        }
    }

    static MethodInfo? FindExport(Assembly assembly)
    {
        var main = assembly.GetType("GodotPlugins.Game.Main");
        if (main == null)
            return null;
        foreach (var method in main.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
        {
            var entry = method.GetCustomAttribute<UnmanagedCallersOnlyAttribute>();
            if (entry != null && entry.EntryPoint == ExportName)
                return method;
        }

        return null;
    }

    // 游戏入口返回后，引擎还会在这个进程里继续加载依赖。探测目录不能只在调用期间有效。
    static Assembly? ResolveDependency(AssemblyLoadContext context, AssemblyName name)
    {
        if (string.IsNullOrEmpty(name.Name))
            return null;
        string[] dirs;
        lock (ProbeDirs)
            dirs = ProbeDirs.ToArray();
        for (var i = dirs.Length - 1; i >= 0; i--)
        {
            var candidate = Path.Combine(dirs[i], name.Name + ".dll");
            if (!File.Exists(candidate))
                continue;
            try
            {
                return context.LoadFromAssemblyPath(Path.GetFullPath(candidate));
            }
            catch (Exception)
            {
            }
        }

        return null;
    }

    static bool HookFrame()
    {
        var godot = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "GodotSharp");
        var engine = godot?.GetType("Godot.Engine");
        var loop = engine?.GetMethod("GetMainLoop", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null);
        var frame = loop?.GetType().GetEvent("ProcessFrame");
        if (loop == null || frame?.EventHandlerType == null)
            return false;
        var handler = Delegate.CreateDelegate(frame.EventHandlerType, typeof(Fix), nameof(OnFrame));
        frame.AddEventHandler(loop, handler);
        return true;
    }

    public static void OnFrame()
    {
        try
        {
            Step();
        }
        catch (Exception ex)
        {
            Log(ex.GetType().Name + " 失败");
        }
    }

    static void Step()
    {
        _frame++;
        if (_game == null)
        {
            if (ShouldFindGame(_frame, _saveWasLoaded))
                _game = FindGame();
        }
        else if (_saveWasLoaded && !IsSaveLoaded(_game))
        {
            _game = FindGame();
        }

        var saveLoaded = IsSaveLoaded(_game);
        if (!saveLoaded)
        {
            _saveWasLoaded = false;
            LogState("存档未加载");
            return;
        }

        _saveWasLoaded = true;
        LogState("存档已加载");
    }

    static bool ShouldFindGame(int frame, bool saveWasLoaded)
        => frame % (saveWasLoaded ? FindIntervalAfterLoad : FindIntervalStartup) == 0;

    static object? FindGame()
    {
        var godot = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "GodotSharp");
        var engine = godot?.GetType("Godot.Engine");
        var loop = engine?.GetMethod("GetMainLoop", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null);
        var root = loop?.GetType().GetProperty("Root")?.GetValue(loop);
        return root == null ? null : Walk(root, 0);
    }

    static object? Walk(object node, int depth)
    {
        if (depth > 30)
            return null;
        if (LooksLikeGame(node))
            return node;
        foreach (var property in node.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || property.Name is not ("Game" or "CurrentGame"))
                continue;
            try
            {
                var value = property.GetValue(node);
                if (LooksLikeGame(value))
                    return value;
            }
            catch (Exception)
            {
            }
        }

        var children = node.GetType().GetMethod("GetChildren", Type.EmptyTypes)?.Invoke(node, null) as System.Collections.IEnumerable;
        if (children == null)
            return null;
        foreach (var child in children)
        {
            if (child == null)
                continue;
            var found = Walk(child, depth + 1);
            if (found != null)
                return found;
        }

        return null;
    }

    static bool LooksLikeGame(object? value)
        => value != null
           && value.GetType().GetProperty("IsSaveLoaded") != null
           && value.GetType().GetProperty("ActionManager") != null;

    static bool IsSaveLoaded(object? game)
        => game != null && game.GetType().GetProperty("IsSaveLoaded")?.GetValue(game) is true;

    static void LogState(string state)
    {
        if (_lastState == state)
            return;
        _lastState = state;
        Log(state);
    }

    static void Log(string line)
    {
        try
        {
            File.AppendAllText(_logPath!, line + Environment.NewLine);
        }
        catch (Exception)
        {
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate byte GameInit(nint godotDllHandle, nint outManagedCallbacks, nint unmanagedCallbacks, int unmanagedCallbacksSize);
}
