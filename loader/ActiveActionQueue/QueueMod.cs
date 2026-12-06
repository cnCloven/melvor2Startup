using System.Reflection;

namespace ActiveActionQueue;

public sealed class QueueMod
{
    public void OnLoad()
    {
        string? directory;
        try
        {
            directory = Path.GetDirectoryName(typeof(QueueMod).Assembly.Location);
        }
        catch (Exception)
        {
            return;
        }

        if (string.IsNullOrEmpty(directory))
            return;

        var log = new ModLog(Path.Combine(directory, "ActiveActionQueue.log"));
        try
        {
            var dll = GameDll.BesideMods(directory);
            if (dll == null)
            {
                log.Line("没有游戏程序集，失败");
                log.Line("停止驱动");
                return;
            }

            var startMembers = StartMemberScanner.ReadFile(dll);
            var start = StartMemberGate.Decide(startMembers);
            var stop = StopMemberGate.Match(StopMemberScanner.ReadFile(dll));
            log.Line(InspectionLog.Format(start, stop));
            var session = new QueueSession(directory, log, start, stop.Ok && start.MayCall);
            var thread = new System.Threading.Thread(() =>
            {
                System.Threading.Thread.Sleep(8000);
                try
                {
                    if (!session.HookFrame())
                    {
                        log.Line("没有帧回调，停止驱动");
                        session.Halt();
                    }
                }
                catch (Exception ex)
                {
                    log.Line(ex.GetType().Name + " 失败");
                    log.Line("停止驱动");
                    session.Halt();
                }
            })
            {
                IsBackground = true,
            };
            thread.Start();
        }
        catch (Exception ex)
        {
            log.Line(ex.GetType().Name + " 失败");
            log.Line("停止驱动");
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

public sealed class ModLog
{
    readonly string _path;

    public ModLog(string path) => _path = path;

    public void Line(string text)
    {
        try
        {
            File.AppendAllText(_path, text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\n', '\n') + Environment.NewLine);
        }
        catch (Exception)
        {
        }
    }
}

sealed class QueueSession
{
    const int FindIntervalStartup = 600;
    const int FindIntervalAfterLoad = 30;

    readonly string _directory;
    readonly ModLog _log;
    readonly StartMemberDecision _start;
    readonly QueueLoop _loop;
    object? _game;
    int _frame;
    bool _saveWasLoaded;
    bool _loggedOfflineGap;
    bool _met;
    bool _stopped;
    bool _bankFullArmed;

    public QueueSession(string directory, ModLog log, StartMemberDecision start, bool driving)
    {
        _directory = directory;
        _log = log;
        _start = start;
        _loop = new QueueLoop(driving);
    }

    public void Halt() => _loop.Halt();

    public bool HookFrame()
    {
        var godot = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "GodotSharp");
        var engine = godot?.GetType("Godot.Engine");
        var loop = engine?.GetMethod("GetMainLoop", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null);
        var frame = loop?.GetType().GetEvent("ProcessFrame");
        _log.Line("HookFrame loop=" + (loop?.GetType().FullName ?? "null") + " frame=" + (frame?.EventHandlerType?.FullName ?? "null"));
        if (loop == null || frame?.EventHandlerType == null)
            return false;
        var handler = Delegate.CreateDelegate(frame.EventHandlerType, this, nameof(OnFrame));
        frame.AddEventHandler(loop, handler);
        return true;
    }

    public void OnFrame()
    {
        try
        {
            Step();
        }
        catch (Exception ex)
        {
            _log.Line(ex.GetType().Name + " 失败");
            _log.Line("inner=" + (ex.InnerException?.GetType().FullName ?? "null") + " msg=" + (ex.InnerException?.Message ?? ""));
            _log.Line("stack=" + (ex.InnerException?.StackTrace ?? ex.StackTrace));
            Halt();
        }
    }

    void Step()
    {
        _frame++;
        if ((_frame % 60) == 0)
            _log.Line("帧 " + _frame + " game=" + (_game != null) + " save=" + (_game != null && LiveWorld.IsSaveLoaded(_game)));
        if (_game == null)
        {
            if (ShouldFindGame(_frame, _saveWasLoaded))
                _game = LiveWorld.FindGame();
        }
        else if (_saveWasLoaded && !LiveWorld.IsSaveLoaded(_game))
        {
            _game = LiveWorld.FindGame();
        }

        var game = _game;
        var saveLoaded = LiveWorld.IsSaveLoaded(game);
        if (!saveLoaded)
        {
            if (_saveWasLoaded)
                _loop.ResetCatalog();
            _saveWasLoaded = false;
            _met = false;
            _stopped = false;
            var idle = _loop.Tick(new LoopView { SaveLoaded = false, ProcessAlive = true }, new QueuePlan());
            if (idle.Start)
                _log.Line("调度在存档未加载时要开始，停止驱动");
            return;
        }

        var offline = LiveWorld.IsOffline(game, out var sawOfflineFlag);
        if (!sawOfflineFlag && !_loggedOfflineGap)
        {
            _loggedOfflineGap = true;
            _log.Line("没有离线结算标志");
        }

        if (_bankFullArmed && LiveWorld.QueueStopRaised(game))
            _met = true;

        var planPath = Path.Combine(_directory, "plans.json");
        var plan = PlanStore.Read(planPath) ?? new QueuePlan();
        var view = new LoopView
        {
            SaveLoaded = true,
            Offline = offline,
            ProcessAlive = true,
            CurrentRunning = LiveWorld.CurrentRunning(game, CurrentId(plan)),
            ConditionMet = _met,
            ActionStopped = _stopped,
        };
        if (_frame % 300 == 0)
        {
            _log.Line("V running=" + view.CurrentRunning + " met=" + view.ConditionMet + " stopped=" + view.ActionStopped + " idx=" + plan.Index);
            var actions = game?.GetType().GetProperty("ActionManager")?.GetValue(game)?.GetType().GetProperty("ActiveActions")?.GetValue(game?.GetType().GetProperty("ActionManager")?.GetValue(game)) as System.Collections.IEnumerable;
            if (actions != null)
            {
                foreach (var a in actions)
                {
                    if (a == null)
                        continue;
                    var desc = a.GetType().GetProperty("CurrentDescription")?.GetValue(a);
                    var did = desc?.GetType().GetProperty("Id")?.GetValue(desc) as string ?? "?";
                    var started = a.GetType().GetProperty("IsStarted")?.GetValue(a);
                    _log.Line("V action " + a.GetType().Name + " desc=" + did + " started=" + started);
                }
            }
        }
        var beforeIndex = plan.Index;
        var beforePaused = plan.Paused;
        var outcome = _loop.Tick(view, plan);
        _saveWasLoaded = true;
        if (view.ActionStopped)
        {
            _met = false;
            _stopped = false;
            _bankFullArmed = false;
        }

        if (outcome.WriteCatalog && game != null)
        {
            var actions = LiveWorld.ListActions(game);
            CatalogStore.Write(Path.Combine(_directory, "catalog.json"), actions);
        }

        if (outcome.Start && outcome.ActionId != null && outcome.Stop != null && game != null)
        {
            if (!LiveStop.TryHand(game, outcome.ActionId, outcome.Stop, MarkMet, _log))
            {
                _log.Line("设停止条件失败");
                _loop.CancelArm();
                _loop.Halt();
            }
            else if (!LiveStop.TryStart(game, _start, outcome.ActionId, _log))
            {
                _loop.CancelArm();
                _loop.Halt();
            }
            else
            {
                _bankFullArmed = outcome.Stop.Kind == StopKind.BankFull;
                LiveStop.WatchStopped(game, outcome.ActionId, MarkStopped);
            }
        }

        if (plan.Index != beforeIndex || plan.Paused != beforePaused)
        {
            var latest = PlanStore.Read(planPath) ?? plan;
            latest.Index = plan.Index;
            latest.Paused = plan.Paused;
            PlanStore.Write(planPath, latest);
        }
    }

    internal static bool ShouldFindGame(int frame, bool saveWasLoaded)
        => frame % (saveWasLoaded ? FindIntervalAfterLoad : FindIntervalStartup) == 0;

    void MarkMet(bool met)
    {
        if (met)
            _met = true;
    }

    void MarkStopped() => _stopped = true;

    static string CurrentId(QueuePlan plan)
        => plan.Index >= 0 && plan.Index < plan.Items.Count ? plan.Items[plan.Index].ActionId : "";
}

static class LiveWorld
{
    public static object? FindGame()
    {
        var godot = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "GodotSharp");
        var engine = godot?.GetType("Godot.Engine");
        var loop = engine?.GetMethod("GetMainLoop", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null);
        return FindGameFrom(loop);
    }

    internal static object? FindGameFrom(object? loop)
    {
        var root = loop?.GetType().GetProperty("Root")?.GetValue(loop);
        if (root == null)
            return null;
        var found = Walk(root, 0);
        if (found != null)
            return found;
        var scene = loop?.GetType().GetProperty("CurrentScene")?.GetValue(loop);
        return scene == null ? null : Walk(scene, 0);
    }

    static object? Walk(object node, int depth)
    {
        if (depth > 30)
            return null;
        if (LooksLikeGame(node))
            return node;
        foreach (var property in node.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic))
        {
            if (property.GetIndexParameters().Length > 0 || property.Name is not ("Game" or "CurrentGame" or "GameDriver"))
                continue;
            try
            {
                var value = property.GetValue(node);
                if (LooksLikeGame(value))
                    return value;
                var nested = Walk(value, depth + 1);
                if (nested != null)
                    return nested;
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

    public static bool IsSaveLoaded(object? game)
        => game != null && game.GetType().GetProperty("IsSaveLoaded")?.GetValue(game) is true;

    public static bool IsOffline(object? game, out bool sawFlag)
    {
        sawFlag = false;
        var flags = game?.GetType().GetProperty("Flags")?.GetValue(game);
        var property = flags?.GetType().GetProperty("IsOffline");
        if (property == null)
            return false;
        sawFlag = true;
        return property.GetValue(flags) is true;
    }

    public static bool CurrentRunning(object? game, string actionId)
    {
        var actions = Actions(game);
        if (actions == null)
            return false;
        foreach (var action in actions)
        {
            if (action == null)
                continue;
            if (action.GetType().GetProperty("IsStarted")?.GetValue(action) is false)
                continue;
            if (actionId.Length == 0 || Matches(action, actionId))
                return true;
        }

        return false;
    }

    public static bool QueueStopRaised(object? game)
    {
        var actions = Actions(game);
        if (actions == null)
            return false;
        foreach (var action in actions)
        {
            if (action?.GetType().GetProperty("QueueStop")?.GetValue(action) is true)
                return true;
        }

        return false;
    }

    static System.Collections.IEnumerable? Actions(object? game)
    {
        var manager = game?.GetType().GetProperty("ActionManager")?.GetValue(game);
        return manager?.GetType().GetProperty("ActiveActions")?.GetValue(manager) as System.Collections.IEnumerable;
    }

    static bool Matches(object action, string actionId)
    {
        var description = action.GetType().GetProperty("CurrentDescription")?.GetValue(action);
        var id = description?.GetType().GetProperty("Id")?.GetValue(description) as string;
        if (id == actionId)
            return true;
        var entity = action.GetType().GetProperty("Entity")?.GetValue(action);
        return entity?.GetType().GetProperty("Id")?.GetValue(entity) as string == actionId;
    }

    public static List<CatalogEntry> ListActions(object game)
    {
        var listed = new List<CatalogEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var entities = game.GetType().GetProperty("Entities")?.GetValue(game);
        var all = entities?.GetType().GetMethod("GetAllObjects")?.Invoke(entities, null) as System.Collections.IEnumerable;
        if (all == null)
            return listed;
        foreach (var entity in all)
        {
            if (entity != null)
                Collect(entity, 0, listed, seen);
        }

        return listed;
    }

    static void Collect(object obj, int depth, List<CatalogEntry> listed, HashSet<string> seen)
    {
        if (depth > 3)
            return;
        var space = obj.GetType().Namespace ?? "";
        if (space.StartsWith("Godot", StringComparison.Ordinal) || space.StartsWith("System", StringComparison.Ordinal))
            return;
        foreach (var property in obj.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0)
                continue;
            if (property.Name is not ("Recipes" or "Config" or "Components"))
                continue;
            object? value;
            try
            {
                value = property.GetValue(obj);
            }
            catch (Exception)
            {
                continue;
            }

            if (value == null)
                continue;
            if (property.Name == "Components" && value is System.Collections.IDictionary dictionary)
            {
                foreach (var child in dictionary.Values)
                {
                    if (child != null)
                        Collect(child, depth + 1, listed, seen);
                }

                continue;
            }

            if (property.Name == "Config")
            {
                Collect(value, depth + 1, listed, seen);
                continue;
            }

            if (value is System.Collections.IEnumerable sequence && value is not string)
            {
                foreach (var item in sequence)
                {
                    if (item != null)
                        TryAdd(item, listed, seen);
                }
            }
        }
    }

    static void TryAdd(object item, List<CatalogEntry> listed, HashSet<string> seen)
    {
        if (item.GetType().GetProperty("Id")?.GetValue(item) is not string id || id.Length == 0)
            return;
        if (!seen.Add(id))
            return;
        var display = item.GetType().GetProperty("DisplayName")?.GetValue(item);
        var name = display?.GetType().GetProperty("Text")?.GetValue(display) as string;
        if (string.IsNullOrWhiteSpace(name))
            name = display?.ToString();
        if (string.IsNullOrWhiteSpace(name))
            name = id;
        listed.Add(new CatalogEntry(id, name));
    }
}

static class LiveStop
{
    public static bool TryHand(object game, string actionId, StopSpec stop, Action<bool> onMet, ModLog log)
    {
        if (stop.Kind == StopKind.BankFull)
            return SetBankFull(log);
        var option = MakeStopOption(game, actionId, stop, log);
        log.Line("TryHand option=" + (option?.GetType().FullName ?? "null"));
        if (option == null)
            return false;
        var component = FindUntil(game, actionId, log);
        log.Line("TryHand until=" + (component?.GetType().FullName ?? "null"));
        var method = component?.GetType().GetMethod("SetStopFromOption", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        log.Line("TryHand setStopFromOption=" + (method == null ? "null" : method.ToString()));
        if (component == null || method == null)
        {
            log.Line("SetStopFromOption 对不上，失败");
            return false;
        }

        method.Invoke(component, new[] { option });
        var cond = component.GetType().GetProperty("StopCondition")?.GetValue(component);
        log.Line("TryHand stopCondition=" + (cond?.GetType().FullName ?? "null"));
        if (cond != null)
        {
            var isMet = cond.GetType().GetProperty("IsMet")?.GetValue(cond);
            log.Line("TryHand condIsMet=" + (isMet?.ToString() ?? "null"));
            var level = cond.GetType().GetProperty("Level")?.GetValue(cond);
            log.Line("TryHand condLevel=" + (level?.ToString() ?? "null"));
        }
        WatchMet(component, onMet);
        return true;
    }

    public static bool TryStart(object game, StartMemberDecision decision, string actionId, ModLog log)
    {
        if (!decision.MayCall || decision.Signature == null || !StartMemberGate.AllowsCall(decision, decision.Signature))
            return false;
        foreach (var entity in EnumerateEntities(game))
        {
            if (entity == null)
                continue;
            var component = FindActionComponent(entity, actionId, log);
            if (component == null)
                continue;
            var method = component.GetType().GetMethod("TryStart", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            if (method == null || ReflectSignature(method) != decision.Signature)
            {
                log.Line("开始成员签名对不上，失败");
                return false;
            }

            var stopMethod = component.GetType().GetMethod("TryStop", BindingFlags.Public | BindingFlags.Instance);
            if (stopMethod != null && stopMethod.GetParameters().Length == 1)
            {
                var stopped = stopMethod.Invoke(component, new object?[] { true });
                log.Line("TS tryStop=" + (stopped?.ToString() ?? "null"));
            }

            var recipe = FindRecipe(component, actionId);
            object? selectArg = recipe;
            var activeRecipes = component.GetType().GetProperty("ActiveRecipes")?.GetValue(component) as System.Collections.IEnumerable;
            if (activeRecipes != null)
            {
                foreach (var ar in activeRecipes)
                {
                    if (ar == null)
                        continue;
                    var key = ar.GetType().GetProperty("Key")?.GetValue(ar);
                    var keyId = key?.GetType().GetProperty("Id")?.GetValue(key) as string;
                    if (keyId == actionId)
                    {
                        selectArg = ar.GetType().GetProperty("Value")?.GetValue(ar);
                        break;
                    }
                }
            }
            else
            {
                log.Line("TS activeRecipes=null");
            }
            log.Line("TS selectArg=" + (selectArg?.GetType().Name ?? "null"));

            if (selectArg != null)
            {
                var select = component.GetType().GetMethod("SelectRecipe", BindingFlags.Public | BindingFlags.Instance);
                if (select != null && select.GetParameters().Length == 1 && select.GetParameters()[0].ParameterType.IsInstanceOfType(selectArg))
                {
                    try
                    {
                        select.Invoke(component, new[] { selectArg });
                        log.Line("TS selectInvoked");
                    }
                    catch (Exception ex)
                    {
                        log.Line("TS selectEx=" + ex.GetType().Name + " " + (ex.InnerException?.Message ?? ex.Message));
                    }
                }
            }
            var selAfter = component.GetType().GetProperty("SelectedRecipe")?.GetValue(component);
            log.Line("TS selectedAfter=" + (selAfter?.GetType().GetProperty("Id")?.GetValue(selAfter) as string ?? "?"));
            var descAfter = component.GetType().GetProperty("CurrentDescription")?.GetValue(component);
            log.Line("TS descAfter=" + (descAfter?.GetType().GetProperty("Id")?.GetValue(descAfter) as string ?? "?"));
            var creating = component.GetType().GetProperty("CreatingRecipe")?.GetValue(component);
            log.Line("TS creating=" + (creating?.GetType().GetProperty("Id")?.GetValue(creating) as string ?? "?"));
            var arCount = component.GetType().GetProperty("ActiveRecipes")?.GetValue(component) as System.Collections.ICollection;
            log.Line("TS arCount=" + (arCount?.Count.ToString() ?? "?"));

            var started = method.Invoke(component, Array.Empty<object?>()) is true;
            if (!started)
            {
                log.Line("TryStart 返回 false，失败");
                return false;
            }

            log.Line("开始主动作 " + actionId);
            return true;
        }

        log.Line("匹配不到组件，失败");
        return false;
    }

    public static void WatchStopped(object game, string actionId, Action onStopped)
    {
        var actions = game.GetType().GetProperty("ActionManager")?.GetValue(game)
            ?.GetType().GetProperty("ActiveActions")?.GetValue(game.GetType().GetProperty("ActionManager")?.GetValue(game));
        if (actions is not System.Collections.IEnumerable list)
            return;
        foreach (var action in list)
        {
            if (action == null)
                continue;
            var stopped = action.GetType().GetEvent("Stopped");
            if (stopped?.EventHandlerType == null)
                continue;
            var invoke = stopped.EventHandlerType.GetMethod("Invoke");
            var parameters = invoke?.GetParameters();
            if (parameters == null || parameters.Length != 2)
                continue;
            var sender = System.Linq.Expressions.Expression.Parameter(parameters[0].ParameterType, "sender");
            var args = System.Linq.Expressions.Expression.Parameter(parameters[1].ParameterType, "args");
            var call = System.Linq.Expressions.Expression.Call(System.Linq.Expressions.Expression.Constant(onStopped), onStopped.GetType().GetMethod("Invoke")!);
            var lambda = System.Linq.Expressions.Expression.Lambda(stopped.EventHandlerType, call, sender, args);
            stopped.AddEventHandler(action, lambda.Compile());
            return;
        }

        _ = actionId;
    }

    static string ReflectSignature(MethodInfo method)
    {
        var args = string.Join(", ", method.GetParameters().Select(p => (p.ParameterType.FullName ?? p.ParameterType.Name) + " " + p.Name));
        var returned = method.ReturnType.FullName ?? method.ReturnType.Name;
        return returned + " " + method.Name + "(" + args + ")";
    }

    static object? FindActionComponent(object entity, string actionId, ModLog? log = null)
    {
        if (entity.GetType().GetProperty("Components")?.GetValue(entity) is not System.Collections.IDictionary components)
            return null;
        foreach (var value in components.Values)
        {
            if (value == null || !IsActionComponent(value))
                continue;
            var id = value.GetType().GetProperty("Id")?.GetValue(value) as string ?? "?";
            var eid = value.GetType().GetProperty("Entity")?.GetValue(value)?.GetType().GetProperty("Id")?.GetValue(value?.GetType().GetProperty("Entity")?.GetValue(value)) as string ?? "?";
            var desc = value.GetType().GetProperty("CurrentDescription")?.GetValue(value);
            var did = desc?.GetType().GetProperty("Id")?.GetValue(desc) as string ?? "?";
            log?.Line("AC " + value.GetType().Name + " id=" + id + " eid=" + eid + " desc=" + did + " want=" + actionId);
            if (value.GetType().Name.Contains("Cooking", StringComparison.Ordinal))
            {
                var config = value.GetType().GetProperty("Config")?.GetValue(value);
                foreach (var prop in config?.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance) ?? Array.Empty<System.Reflection.PropertyInfo>())
                {
                    if (prop.GetIndexParameters().Length > 0 || !prop.Name.Contains("Recipe", StringComparison.Ordinal))
                        continue;
                    if (prop.GetValue(config) is System.Collections.IEnumerable list && list is not string)
                    {
                        var ids = new List<string>();
                        foreach (var r in list)
                            ids.Add(r?.GetType().GetProperty("Id")?.GetValue(r) as string ?? "?");
                        log?.Line("AC cooking config." + prop.Name + "=" + string.Join(",", ids.Take(8)));
                    }
                }
                foreach (var m in value.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (m.Name is "TryStart" or "SelectRecipe" or "SelectCurrentAction" or "StartCreating" or "TryStop")
                    {
                        var ps = string.Join(",", m.GetParameters().Select(x => (x.ParameterType.FullName ?? x.ParameterType.Name) + " " + x.Name));
                        log?.Line("AC cooking sig " + m.Name + "(" + ps + ") -> " + (m.ReturnType.FullName ?? m.ReturnType.Name));
                    }
                }
            }
            if (ComponentMatches(value, actionId))
                return value;
        }

        return null;
    }

    static bool IsActionComponent(object component)
    {
        for (var type = component.GetType(); type != null; type = type.BaseType)
        {
            if (type.Name == "ActionComponent")
                return true;
        }

        return false;
    }

    static bool ComponentMatches(object component, string actionId)
    {
        if (component.GetType().GetProperty("Id")?.GetValue(component) as string == actionId)
            return true;
        var entity = component.GetType().GetProperty("Entity")?.GetValue(component);
        if (entity?.GetType().GetProperty("Id")?.GetValue(entity) as string == actionId)
            return true;
        var description = component.GetType().GetProperty("CurrentDescription")?.GetValue(component);
        if (description?.GetType().GetProperty("Id")?.GetValue(description) as string == actionId)
            return true;
        return FindRecipe(component, actionId) != null;
    }

    static bool SetBankFull(ModLog log)
    {
        var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "GamesByMalcs.Melvor2");
        var manager = asm?.GetType("GamesByMalcs.Melvor2.Settings.LocalSettingsManager");
        var settings = manager?.GetProperty("Settings", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        var gameSettings = settings?.GetType().GetProperty("Game")?.GetValue(settings);
        var property = gameSettings?.GetType().GetProperty("StopActionOnBankFull");
        if (property == null || !property.CanWrite)
        {
            log.Line("银行满对不上，失败");
            return false;
        }

        property.SetValue(gameSettings, true);
        return true;
    }

    static void WatchMet(object component, Action<bool> onMet)
    {
        var condition = component.GetType().GetProperty("StopCondition")?.GetValue(component);
        var met = condition?.GetType().GetEvent("Met");
        if (condition == null || met?.EventHandlerType == null)
            return;
        if (condition.GetType().GetProperty("IsMet")?.GetValue(condition) is true)
            onMet(true);
        SubscribeBool(met, condition, onMet, "IsMet");
    }

    static void SubscribeBool(EventInfo ev, object target, Action<bool> onMet, string propertyName)
    {
        var invoke = ev.EventHandlerType!.GetMethod("Invoke")!;
        var parameters = invoke.GetParameters();
        var sender = System.Linq.Expressions.Expression.Parameter(parameters[0].ParameterType, "sender");
        var args = System.Linq.Expressions.Expression.Parameter(parameters[1].ParameterType, "args");
        var flag = System.Linq.Expressions.Expression.Property(args, propertyName);
        var call = System.Linq.Expressions.Expression.Call(System.Linq.Expressions.Expression.Constant(onMet), onMet.GetType().GetMethod("Invoke")!, flag);
        ev.AddEventHandler(target, System.Linq.Expressions.Expression.Lambda(ev.EventHandlerType, call, sender, args).Compile());
    }

    static object? MakeStopOption(object game, string actionId, StopSpec stop, ModLog log)
    {
        object? option = stop.Kind switch
        {
            StopKind.Quantity => MakeQuantityOption(game, stop, log),
            StopKind.Level => MakeLevelOption(game, stop),
            StopKind.CraftCount => MakeCraftCountOption(game, actionId, stop),
            _ => null,
        };
        if (option == null)
            log.Line("停止条件对不上，失败");
        return option;
    }

    static object? MakeQuantityOption(object game, StopSpec stop, ModLog? log = null)
    {
        if (stop.ItemOrCurrencyId == null || stop.Amount == null)
            return null;
        var wallet = FindInventoryWallet(game, log);
        log?.Line("Q wallet=" + (wallet?.GetType().FullName ?? "null"));
        if (wallet == null)
            return null;
        var type = game.GetType().Assembly.GetType("GamesByMalcs.Melvor2.Components.Actions.StopOptions.OwnProductStopOption");
        log?.Line("Q type=" + (type?.FullName ?? "null"));
        var ctor = type?.GetConstructors().FirstOrDefault(c =>
        {
            var p = c.GetParameters();
            return p.Length == 3 && p[0].ParameterType.IsInstanceOfType(wallet);
        });
        log?.Line("Q ctor=" + (ctor == null ? "null" : string.Join(",", ctor.GetParameters().Select(x => x.ParameterType.Name))));
        if (ctor == null)
            return null;
        object? option;
        if (TryData(game, "GamesByMalcs.Melvor2.Data.Items.Item", stop.ItemOrCurrencyId, out var item))
        {
            log?.Line("Q item found=" + (item?.GetType().FullName ?? "null"));
            var items = Array.CreateInstance(item!.GetType(), 1);
            items.SetValue(item, 0);
            var currencies = Array.CreateInstance(game.GetType().Assembly.GetType("GamesByMalcs.Melvor2.Data.Currencies.Currency")!, 0);
            option = ctor.Invoke(new object?[] { wallet, items, currencies });
        }
        else if (TryData(game, "GamesByMalcs.Melvor2.Data.Currencies.Currency", stop.ItemOrCurrencyId, out var currency))
        {
            log?.Line("Q currency found=" + (currency?.GetType().FullName ?? "null"));
            var items = Array.CreateInstance(game.GetType().Assembly.GetType("GamesByMalcs.Melvor2.Data.Items.Item")!, 0);
            var currencies = Array.CreateInstance(currency!.GetType(), 1);
            currencies.SetValue(currency, 0);
            option = ctor.Invoke(new object?[] { wallet, items, currencies });
        }
        else
        {
            log?.Line("Q neither item nor currency for " + stop.ItemOrCurrencyId);
            return null;
        }

        var selected = option!.GetType().GetProperty("SelectedItemIndex");
        if (selected?.CanWrite == true)
            selected.SetValue(option, 0);
        var quantity = option.GetType().GetProperty("Quantity");
        if (quantity?.CanWrite != true)
            return null;
        quantity.SetValue(option, quantity.PropertyType == typeof(long) ? stop.Amount.Value : (int)stop.Amount.Value);
        return option;
    }

    static object? MakeLevelOption(object game, StopSpec stop)
    {
        if (stop.SkillId == null || stop.Level == null)
            return null;
        var experience = FindExperience(game, stop.SkillId);
        if (experience == null)
            return null;
        var type = game.GetType().Assembly.GetType("GamesByMalcs.Melvor2.Components.ActionUntilX.LevelStopOption");
        var ctor = type?.GetConstructors().FirstOrDefault(c =>
        {
            var p = c.GetParameters();
            return p.Length == 1 && p[0].ParameterType.IsInstanceOfType(experience);
        });
        if (ctor == null)
            return null;
        var option = ctor.Invoke(new object?[] { experience });
        var level = option!.GetType().GetProperty("Level");
        if (level?.CanWrite != true)
            return null;
        level.SetValue(option, stop.Level.Value);
        return option;
    }

    static object? MakeCraftCountOption(object game, string actionId, StopSpec stop)
    {
        if (stop.Count == null)
            return null;
        foreach (var entity in EnumerateEntities(game))
        {
            if (entity == null)
                continue;
            var component = FindActionComponent(entity, actionId);
            if (component == null)
                continue;
            var recipe = FindRecipe(component, actionId);
            if (recipe == null)
                continue;
            var optionType = FindRecipeStopOptionType(component, recipe);
            var ctor = optionType?.GetConstructors().FirstOrDefault(c =>
            {
                var p = c.GetParameters();
                return p.Length == 2 && p[0].ParameterType.IsInstanceOfType(component) && p[1].ParameterType.IsInstanceOfType(recipe);
            });
            if (ctor == null)
                continue;
            var option = ctor.Invoke(new object?[] { component, recipe });
            var count = option!.GetType().GetProperty("Count");
            if (count?.CanWrite != true)
                return null;
            count.SetValue(option, stop.Count.Value);
            return option;
        }

        return null;
    }

    static object? FindRecipe(object component, string actionId)
    {
        var config = component.GetType().GetProperty("Config")?.GetValue(component);
        if (config == null)
            return null;
        foreach (var property in config.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || !property.Name.Contains("Recipe", StringComparison.Ordinal))
                continue;
            object? value;
            try
            {
                value = property.GetValue(config);
            }
            catch (Exception)
            {
                continue;
            }

            if (value is not System.Collections.IEnumerable list || list is string)
                continue;
            foreach (var recipe in list)
            {
                if (recipe != null && recipe.GetType().GetProperty("Id")?.GetValue(recipe) as string == actionId)
                    return recipe;
            }
        }

        return null;
    }

    static Type? FindRecipeStopOptionType(object component, object recipe)
    {
        foreach (var type in component.GetType().Assembly.GetTypes())
        {
            if (type.Name is not ("RecipeCreationsStopOption" or "RecipeCooksStopOption") || type.IsAbstract)
                continue;
            if (type.GetConstructors().Any(c =>
            {
                var p = c.GetParameters();
                return p.Length == 2 && p[0].ParameterType.IsInstanceOfType(component) && p[1].ParameterType.IsInstanceOfType(recipe);
            }))
                return type;
        }

        return null;
    }

    static object? FindUntil(object game, string actionId, ModLog? log = null)
    {
        foreach (var entity in EnumerateEntities(game))
        {
            if (entity == null)
                continue;
            var eid = entity.GetType().GetProperty("Id")?.GetValue(entity) as string ?? "?";
            if (eid.Contains("Cooking", StringComparison.Ordinal) || eid.Contains("Crafting", StringComparison.Ordinal) || eid.Contains("Mining", StringComparison.Ordinal))
            {
                if (entity.GetType().GetProperty("Components")?.GetValue(entity) is System.Collections.IDictionary comps)
                {
                    foreach (var value in comps.Values)
                    {
                        if (value == null)
                            continue;
                        var hasSSC = value.GetType().GetMethod("SetStopCondition", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) != null;
                        var hasSSFO = value.GetType().GetMethod("SetStopFromOption", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) != null;
                        var hasSSO = value.GetType().GetMethod("set_SelectedStopOption", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) != null;
                        log?.Line("U " + eid + " comp=" + value.GetType().Name + " SSC=" + hasSSC + " SSFO=" + hasSSFO + " SSO=" + hasSSO);
                    }
                }
            }
            var hit = ComponentWith(entity, "SetStopFromOption");
            if (hit != null)
                log?.Line("U entity " + eid + " comp=" + hit.GetType().Name + " match=" + EntityMatches(entity, actionId));
            if (hit != null && EntityMatches(entity, actionId))
                return hit;
        }

        return null;
    }

    static object? FindExperience(object game, string skillId)
    {
        foreach (var entity in EnumerateEntities(game))
        {
            if (entity == null || entity.GetType().GetProperty("Id")?.GetValue(entity) as string != skillId)
                continue;
            var components = entity.GetType().GetProperty("Components")?.GetValue(entity) as System.Collections.IDictionary;
            if (components == null)
                continue;
            foreach (var value in components.Values)
            {
                if (value != null && value.GetType().Name.Contains("Experience", StringComparison.Ordinal))
                    return value;
            }
        }

        return null;
    }

    static object? FindInventoryWallet(object game, ModLog? log = null)
    {
        var count = 0;
        foreach (var entity in EnumerateEntities(game))
        {
            if (entity == null)
                continue;
            count++;
            var id = entity.GetType().GetProperty("Id")?.GetValue(entity) as string ?? "";
            if (count <= 40 || id.Contains("Bank", StringComparison.Ordinal))
                log?.Line("W entity " + count + " id=" + id + " type=" + entity.GetType().Name);
            if (!id.Contains("Bank", StringComparison.Ordinal))
                continue;
            var comps = entity.GetType().GetProperty("Components")?.GetValue(entity);
            log?.Line("W bank comps type=" + (comps?.GetType().FullName ?? "null"));
            if (comps is not System.Collections.IDictionary components)
                continue;
            foreach (var value in components.Values)
            {
                if (value == null)
                    continue;
                var ifaces = string.Join(",", value.GetType().GetInterfaces().Select(i => i.Name));
                log?.Line("W bank comp " + value.GetType().Name + " ifaces=" + ifaces);
                if (ImplementsInterface(value, "IInventoryWalletComponent"))
                    return value;
            }
        }

        return null;
    }

    static bool ImplementsInterface(object value, string interfaceName)
    {
        foreach (var iface in value.GetType().GetInterfaces())
        {
            if (iface.Name == interfaceName)
                return true;
        }

        return false;
    }

    static bool TryData(object game, string typeName, string id, out object? value)
    {
        value = null;
        var data = game.GetType().GetProperty("Data")?.GetValue(game);
        var type = game.GetType().Assembly.GetType(typeName);
        if (data == null || type == null)
            return false;
        var method = data.GetType().GetMethods().FirstOrDefault(m => m.Name == "TryGetObject" && m.IsGenericMethodDefinition && m.GetParameters().Length == 2);
        if (method == null)
            return false;
        var args = new object?[] { id, null };
        var ok = method.MakeGenericMethod(type).Invoke(data, args) is true;
        value = args[1];
        return ok && value != null;
    }

    static IEnumerable<object?> EnumerateEntities(object game)
    {
        var entities = game.GetType().GetProperty("Entities")?.GetValue(game);
        var all = entities?.GetType().GetMethod("GetAllObjects")?.Invoke(entities, null) as System.Collections.IEnumerable;
        if (all == null)
            yield break;
        foreach (var entity in all)
            yield return entity;
    }

    static object? ComponentWith(object entity, string methodName)
    {
        if (entity.GetType().GetProperty("Components")?.GetValue(entity) is not System.Collections.IDictionary components)
            return null;
        foreach (var value in components.Values)
        {
            if (value?.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) != null)
                return value;
        }

        return null;
    }

    static bool EntityMatches(object entity, string actionId)
    {
        if (entity.GetType().GetProperty("Id")?.GetValue(entity) as string == actionId)
            return true;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var listed = new List<CatalogEntry>();
        var collect = typeof(LiveWorld).GetMethod("Collect", BindingFlags.NonPublic | BindingFlags.Static);
        collect?.Invoke(null, new object?[] { entity, 0, listed, seen });
        return listed.Any(entry => entry.Id == actionId);
    }
}
