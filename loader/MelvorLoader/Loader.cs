using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace MelvorLoader;

public static class Loader
{
    const string ExportName = "godotsharp_game_main_init";

    static readonly List<string> ProbeDirs = new();

    static Loader()
    {
        Trace("static");
        AssemblyLoadContext.Default.Resolving += ResolveDependency;
    }

    static void Trace(string line)
    {
        try
        {
            File.AppendAllText(
                Path.Combine(Path.GetTempPath(), "melvor-loader-trace.log"),
                DateTime.Now.ToString("HH:mm:ss.fff ") + line + Environment.NewLine);
        }
        catch (Exception)
        {
        }
    }

    internal static byte Run(string loaderDirectory, nint godotDllHandle, nint outManagedCallbacks, nint unmanagedCallbacks, int unmanagedCallbacksSize)
    {
        Trace("run base=" + loaderDirectory + " a=" + godotDllHandle + " b=" + outManagedCallbacks + " c=" + unmanagedCallbacks + " d=" + unmanagedCallbacksSize);
        if (!TryGameLayout(loaderDirectory, out var gameDir, out var gameDll))
        {
            Trace("layout-miss");
            return 0;
        }

        Trace("layout game=" + gameDir + " dll=" + gameDll);
        AddProbe(Path.GetDirectoryName(gameDll));
        AppendLog(gameDir, "加载器已运行");
        byte result;
        try
        {
            result = CallGame(gameDll, godotDllHandle, outManagedCallbacks, unmanagedCallbacks, unmanagedCallbacksSize);
        }
        catch (Exception ex)
        {
            Trace("call-failed " + ex);
            AppendLog(gameDir, ExportName + " 调用失败 " + ex.GetType().Name);
            return 0;
        }

        if (result == 0)
            return 0;

        try
        {
            LoadMods(gameDir);
        }
        catch (Exception ex)
        {
            AppendLog(gameDir, "mods 加载失败 " + ex.GetType().Name);
        }

        return result;
    }

    internal static void LoadMods(string gameDir)
    {
        var modsDir = Path.Combine(gameDir, "mods");
        if (!Directory.Exists(modsDir))
            return;

        foreach (var dll in EnumerateModDlls(modsDir))
        {
            try
            {
                LoadMod(gameDir, dll);
            }
            catch (Exception ex)
            {
                AppendLog(gameDir, Path.GetFileName(dll) + " 加载失败 " + ExceptionType(ex).Name);
            }
        }
    }

    static bool TryGameLayout(string loaderDirectory, out string gameDir, out string gameDll)
    {
        gameDir = "";
        gameDll = "";
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(loaderDirectory));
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
            Trace("native-export " + export);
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
        Trace("loaded " + assembly.FullName);
        var method = FindExport(assembly) ?? throw new EntryPointNotFoundException(ExportName);
        Trace("method " + method.DeclaringType + "::" + method.Name);
        RuntimeHelpers.PrepareMethod(method.MethodHandle);
        var pointer = method.MethodHandle.GetFunctionPointer();
        Trace("fp " + pointer);
        if (pointer == 0)
            throw new InvalidOperationException("null function pointer");
        var managed = Marshal.GetDelegateForFunctionPointer<GameInit>(pointer);
        var result = managed(godotDllHandle, outManagedCallbacks, unmanagedCallbacks, unmanagedCallbacksSize);
        Trace("game-result " + result);
        return result;
    }

    static void LoadMod(string gameDir, string dll)
    {
        AddProbe(Path.GetDirectoryName(Path.GetFullPath(dll)));
        var assembly = LoadAssembly(dll);
        var types = LoadableTypes(assembly);
        var loaded = false;
        foreach (var type in types)
        {
            if (!HasOnLoad(type))
                continue;
            loaded = true;
            var instance = Activator.CreateInstance(type);
            foreach (var method in OnLoadMethods(type))
                method.Invoke(instance, null);
        }

        if (!loaded)
            AppendLog(gameDir, Path.GetFileName(dll) + " 没有入口");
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

    static bool HasOnLoad(Type type)
    {
        if (type.IsAbstract || !type.IsClass)
            return false;
        if (!type.IsPublic && !type.IsNestedPublic)
            return false;
        if (type.GetConstructor(Type.EmptyTypes) == null)
            return false;
        return OnLoadMethods(type).Any();
    }

    static IEnumerable<MethodInfo> OnLoadMethods(Type type)
        => type.GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .Where(method => method.Name == "OnLoad" && method.GetParameters().Length == 0);

    static IEnumerable<Type> LoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(type => type != null)!;
        }
    }

    static IEnumerable<string> EnumerateModDlls(string modsDir)
    {
        foreach (var dll in Directory.EnumerateFiles(modsDir, "*.dll").OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            yield return dll;
        foreach (var dir in Directory.EnumerateDirectories(modsDir).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var dll in Directory.EnumerateFiles(dir, "*.dll").OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                yield return dll;
        }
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

    static void AppendLog(string gameDir, string line)
    {
        try
        {
            File.AppendAllText(Path.Combine(gameDir, "MelvorLoader.log"), line + Environment.NewLine);
        }
        catch (Exception)
        {
        }
    }

    static Type ExceptionType(Exception ex)
        => ex is TargetInvocationException { InnerException: { } inner } ? inner.GetType() : ex.GetType();

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate byte GameInit(nint godotDllHandle, nint outManagedCallbacks, nint unmanagedCallbacks, int unmanagedCallbacksSize);
}
