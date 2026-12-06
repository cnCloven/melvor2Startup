using System.Reflection;

namespace AutoLoadSave;

public sealed class AutoLoadSaveMod
{
    public void OnLoad()
    {
        string? directory;
        try
        {
            directory = Path.GetDirectoryName(typeof(AutoLoadSaveMod).Assembly.Location);
        }
        catch (Exception)
        {
            return;
        }

        if (string.IsNullOrEmpty(directory))
            return;

        var log = new ModLog(Path.Combine(directory, "AutoLoadSave.log"));
        var session = new LoadSession(log);
        var thread = new System.Threading.Thread(() =>
        {
            System.Threading.Thread.Sleep(8000);
            try
            {
                if (!session.HookFrame())
                {
                    log.Line("没有帧回调，停止");
                    session.Halt();
                }
            }
            catch (Exception ex)
            {
                log.Line(ex.GetType().Name + " 失败");
                session.Halt();
            }
        })
        {
            IsBackground = true,
        };
        thread.Start();
    }
}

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

sealed class LoadSession
{
    readonly ModLog _log;
    object? _main;
    bool _requested;
    bool _done;
    bool _halted;
    bool _loggedFindFail;
    string? _lastNotReady;

    public LoadSession(ModLog log) => _log = log;

    public void Halt() => _halted = true;

    public bool HookFrame()
    {
        var godot = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "GodotSharp");
        var engine = godot?.GetType("Godot.Engine");
        var loop = engine?.GetMethod("GetMainLoop", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null);
        var frame = loop?.GetType().GetEvent("ProcessFrame");
        _log.Line("HookFrame loop=" + (loop?.GetType().FullName ?? "null") + " frame=" + (frame?.EventHandlerType?.FullName ?? "null"));
        if (loop == null || frame == null)
            return false;
        var handler = Delegate.CreateDelegate(frame.EventHandlerType!, this, nameof(OnFrame));
        frame.AddEventHandler(loop, handler);
        return true;
    }

    void OnFrame()
    {
        if (_halted || _done)
            return;
        try
        {
            if (_main == null)
                _main = FindMain(_log);
            if (_main == null)
            {
                if (!_loggedFindFail)
                {
                    _log.Line("没找到 Main，继续重试");
                    _loggedFindFail = true;
                }

                return;
            }
            if (!_loggedFindFail)
            {
                _log.Line("找到 Main " + _main.GetType().FullName);
                _loggedFindFail = true;
            }
            if (_requested)
                return;
            _requested = true;
            if (TryLoadSave(_main))
                _done = true;
            else
                _requested = false;
        }
        catch (Exception ex)
        {
            _log.Line("帧回调异常 " + ex.GetType().Name + " " + ex.Message);
            _done = true;
        }
    }

    void LogNotReady(string mode, bool loading)
    {
        var key = mode + "/" + loading;
        if (_lastNotReady == key)
            return;
        _lastNotReady = key;
        _log.Line("游戏未就绪 mode=" + mode + " loading=" + loading + "，重试");
    }

    bool TryLoadSave(object main)
    {
        var assembly = main.GetType().Assembly;
        var state = main.GetType().GetProperty("State")?.GetValue(main);
        var mode = state?.GetType().GetProperty("Mode")?.GetValue(state);
        var isLoading = main.GetType().GetProperty("IsLoadingState", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(main);
        if (mode?.ToString() != "MainMenu" || isLoading is true)
        {
            LogNotReady(mode?.ToString() ?? "", isLoading is true);
            return false;
        }

        var saveManager = assembly.GetType("GamesByMalcs.Melvor2.Saves.SaveManager");
        if (saveManager == null)
        {
            _log.Line("没有 SaveManager");
            return false;
        }

        _log.Line("main 程序集 " + main.GetType().Assembly.Location);
        _log.Line("saveManager 程序集 " + saveManager.Assembly.Location);
        _log.Line("同一程序集 " + (saveManager.Assembly == main.GetType().Assembly));
        var storedSaves = saveManager.GetProperty("StoredSaves", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        if (storedSaves == null)
        {
            _log.Line("StoredSaves 为空");
            return false;
        }

        _log.Line("StoredSaves 类型 " + storedSaves.GetType().FullName);
        _log.Line("StoredSaves Count " + storedSaves.GetType().GetProperty("Count")?.GetValue(storedSaves));
        var enumerable = storedSaves as System.Collections.IEnumerable;
        if (enumerable == null)
        {
            _log.Line("StoredSaves 不可枚举");
            return false;
        }

        var count = 0;
        foreach (var item in enumerable)
        {
            count++;
            var guid = item.GetType().GetProperty("Key")?.GetValue(item);
            var stored = item.GetType().GetProperty("Value")?.GetValue(item);
            if (guid == null || stored == null)
                continue;
            var saves = stored.GetType().GetProperty("Saves")?.GetValue(stored) as System.Collections.IDictionary;
            if (saves == null || saves.Count == 0)
                continue;
            foreach (System.Collections.DictionaryEntry entry in saves)
            {
                var source = entry.Key;
                _log.Line("找到存档 " + guid + " source=" + (source?.GetType().Name ?? "null"));
                var setActive = saveManager.GetMethod("SetActiveSaveId", BindingFlags.Public | BindingFlags.Static);
                if (setActive == null)
                {
                    _log.Line("没有 SetActiveSaveId");
                    return false;
                }

                try
                {
                    setActive.Invoke(null, new[] { guid, source });
                    _log.Line("已设置活动存档 " + guid);
                }
                catch (Exception ex)
                {
                    _log.Line("SetActiveSaveId 失败 " + ex.GetType().Name + " " + ex.Message);
                    return false;
                }

                var appModeType = assembly.GetType("GamesByMalcs.Melvor2.ApplicationMode");
                var argsType = assembly.GetType("GamesByMalcs.Melvor2.ApplicationModeEventArgs");
                if (appModeType == null || argsType == null)
                {
                    _log.Line("没有 ApplicationMode 类型");
                    return false;
                }

                var gameMode = Enum.Parse(appModeType, "Game");
                var args = Activator.CreateInstance(argsType, gameMode);
                var handler = main.GetType().GetMethod("CurrentViewModeChangeRequestedHandler", BindingFlags.Instance | BindingFlags.NonPublic);
                if (handler == null)
                {
                    _log.Line("没有 CurrentViewModeChangeRequestedHandler");
                    return false;
                }

                try
                {
                    handler.Invoke(main, new[] { (object?)null, args });
                    _log.Line("已请求切换到游戏模式");
                    return true;
                }
                catch (Exception ex)
                {
                    _log.Line("切换失败 " + ex.GetType().Name + " " + ex.Message);
                    return false;
                }
            }
        }

        _log.Line("StoredSaves 里没有存档，枚举数 " + count);
        return false;
    }

    static object? FindMain(ModLog log)
    {
        var godot = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "GodotSharp");
        var engine = godot?.GetType("Godot.Engine");
        var loop = engine?.GetMethod("GetMainLoop", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null);
        var root = loop?.GetType().GetProperty("Root")?.GetValue(loop);
        if (root == null)
        {
            log.Line("Root 为空");
            return null;
        }

        log.Line("Root 类型 " + root.GetType().FullName);
        var children = root.GetType().GetMethod("GetChildren", Type.EmptyTypes)?.Invoke(root, null);
        log.Line("GetChildren 返回 " + (children?.GetType().FullName ?? "null"));
        var enumerable = children as System.Collections.IEnumerable;
        if (enumerable != null)
        {
            var names = new List<string>();
            foreach (var child in enumerable)
            {
                if (child == null)
                    continue;
                names.Add(child.GetType().Name);
                if (names.Count >= 10)
                    break;
            }

            log.Line("Root 子节点 " + string.Join(", ", names));
        }

        var currentScene = loop?.GetType().GetProperty("CurrentScene")?.GetValue(loop);
        log.Line("CurrentScene " + (currentScene?.GetType().FullName ?? "null"));
        if (currentScene != null)
        {
            var found = Walk(currentScene, 0, log);
            if (found != null)
                return found;
        }

        return Walk(root, 0, log);
    }

    static object? Walk(object node, int depth, ModLog log)
    {
        if (depth > 40)
            return null;
        if (node.GetType().Name == "Main")
            return node;
        var children = node.GetType().GetMethod("GetChildren", Type.EmptyTypes)?.Invoke(node, null) as System.Collections.IEnumerable;
        if (children == null)
            return null;
        foreach (var child in children)
        {
            if (child == null)
                continue;
            var found = Walk(child, depth + 1, log);
            if (found != null)
                return found;
        }

        return null;
    }
}
