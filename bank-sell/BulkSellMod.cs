using System.Reflection;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Inventories;
using GamesByMalcs.Melvor2.Entities.Bank;

namespace BankBulkSell;

public sealed class BulkSellMod
{
    readonly List<Row> _rows = new();
    ModLog? _log;
    MemberCatalog? _catalog;
    object? _panel;
    object? _list;
    object? _status;
    bool _hooked;
    bool _loggedAttachMiss;
    int _frame;
    int _attachFails;
    bool _uiReady;
    static System.Threading.Timer? _timer;

    public void OnLoad()
    {
        var directory = Path.GetDirectoryName(typeof(BulkSellMod).Assembly.Location);
        if (string.IsNullOrEmpty(directory))
            directory = AppContext.BaseDirectory;
        _log = new ModLog(Path.Combine(directory, "BankBulkSell.log"));
        _log.Line("已加载");
        var dll = GameDll.BesideMods(directory);
        if (dll == null)
        {
            _catalog = new MemberCatalog(Array.Empty<MemberFact>());
            _log.Line(_catalog.Format());
        }
        else
        {
            try
            {
                _catalog = MemberCatalog.ReadFile(dll);
                _log.Line(_catalog.Format());
            }
            catch (Exception ex)
            {
                _catalog = new MemberCatalog(Array.Empty<MemberFact>());
                _log.Line(_catalog.Format());
                _log.Line(ex.GetType().Name + " 核对失败");
            }
        }

        _log.Line("核对结束");
        _timer = new System.Threading.Timer(_ =>
        {
            try
            {
                _log?.Line("准备挂帧回调");
                HookFrame();
            }
            catch (Exception ex)
            {
                _log?.Line(ex.GetType().Name + " 失败");
            }
        }, null, 8000, System.Threading.Timeout.Infinite);
    }

    void HookFrame()
    {
        if (_hooked)
            return;
        var loop = Scene.MainLoop();
        var frame = loop?.GetType().GetEvent("ProcessFrame");
        if (loop == null || frame?.EventHandlerType == null)
        {
            if (!_loggedAttachMiss)
            {
                _loggedAttachMiss = true;
                _log?.Line("没有场景树");
            }

            return;
        }

        var handler = Delegate.CreateDelegate(frame.EventHandlerType, this, nameof(OnFrame));
        frame.AddEventHandler(loop, handler);
        _hooked = true;
        _log?.Line("已挂上帧回调");
    }

    void OnFrame()
    {
        try
        {
            _frame++;
            if (_uiReady || _frame < 90)
                return;
            if (Attach())
            {
                _uiReady = true;
                _log?.Line("面板已挂上");
            }
        }
        catch (Exception ex)
        {
            _attachFails++;
            if (_attachFails == 1)
                _log?.Line(ex.GetType().Name + " 失败");
            if (_attachFails >= 5)
                _uiReady = true;
            else
                _frame = 0;
        }
    }

    bool Attach()
    {
        var loop = Scene.MainLoop();
        var root = loop?.GetType().GetProperty("Root")?.GetValue(loop);
        if (root == null)
        {
            HookFrame();
            return false;
        }

        var layer = Scene.New("CanvasLayer");
        Scene.Set(layer, "Layer", 120);
        Scene.AddChild(root, layer);
        var open = Scene.New("Button");
        Scene.Set(open, "Text", "批量售卖");
        Scene.Set(open, "Position", Scene.Vector2(24, 72));
        Scene.On(open, "Pressed", this, nameof(TogglePanel));
        Scene.AddChild(layer, open);

        var panel = Scene.New("PanelContainer");
        Scene.Set(panel, "Visible", false);
        Scene.Set(panel, "Position", Scene.Vector2(24, 116));
        try
        {
            var style = Scene.New("StyleBoxFlat");
            Scene.Set(style, "BgColor", Scene.Color(0.08f, 0.09f, 0.12f, 0.94f));
            Scene.Set(style, "ContentMarginLeft", 12f);
            Scene.Set(style, "ContentMarginRight", 12f);
            Scene.Set(style, "ContentMarginTop", 12f);
            Scene.Set(style, "ContentMarginBottom", 12f);
            panel.GetType().GetMethod("AddThemeStyleboxOverride")?.Invoke(panel, new[] { "panel", style });
        }
        catch (Exception)
        {
        }

        var box = Scene.New("VBoxContainer");
        Scene.AddChild(panel, box);
        var status = Scene.New("Label");
        Scene.Set(status, "Text", "批量售卖");
        Scene.AddChild(box, status);
        var scroll = Scene.New("ScrollContainer");
        Scene.Set(scroll, "CustomMinimumSize", Scene.Vector2(360, 420));
        var list = Scene.New("VBoxContainer");
        Scene.Set(list, "CustomMinimumSize", Scene.Vector2(340, 40));
        Scene.AddChild(scroll, list);
        Scene.AddChild(box, scroll);
        var confirm = Scene.New("Button");
        Scene.Set(confirm, "Text", "确认");
        Scene.On(confirm, "Pressed", this, nameof(Confirm));
        Scene.AddChild(box, confirm);
        Scene.AddChild(layer, panel);

        _panel = panel;
        _list = list;
        _status = status;
        return true;
    }

    void TogglePanel()
    {
        if (_panel == null)
            return;
        var visible = Scene.Get(_panel, "Visible") is true;
        Scene.Set(_panel, "Visible", !visible);
        if (!visible)
            Refresh();
    }

    void Refresh()
    {
        if (_list == null || _status == null)
            return;
        foreach (var child in Scene.Children(_list).ToList())
        {
            Scene.Call(_list, "RemoveChild", child);
            Scene.Call(child, "QueueFree");
        }

        _rows.Clear();
        var game = FindGame();
        if (game == null)
        {
            Scene.Set(_status, "Text", "没找到游戏对象");
            return;
        }

        if (!SafeSaveLoaded(game))
        {
            Scene.Set(_status, "Text", "存档未加载");
            return;
        }

        if (SafeOffline(game, out var offline) && offline)
            Scene.Set(_status, "Text", "离线结算进行中");
        else
            Scene.Set(_status, "Text", "选择未锁定的格子");

        var bank = game is Game typed ? FindBank(typed) : null;
        if (bank == null)
            return;
        var groups = new List<Group>();
        var index = 0;
        foreach (var stack in bank.Inventory.Stacks)
        {
            if (stack.IsPlaceholder && stack.Quantity <= 0)
                continue;
            var key = DisplayLogic.GroupKey(TagCategories(stack.Item));
            var group = groups.FirstOrDefault(candidate => candidate.Key == key);
            if (group == null)
            {
                group = new Group(key);
                groups.Add(group);
            }

            group.Stacks.Add((stack, index));
            index++;
        }

        var order = 0;
        foreach (var group in groups)
        {
            var title = Scene.New("Label");
            Scene.Set(title, "Text", DisplayLogic.GroupTitle(group.Key, order));
            try
            {
                title.GetType().GetMethod("AddThemeColorOverride")?.Invoke(title, new object[] { "font_color", Scene.Color(0.95f, 0.78f, 0.3f, 1f) });
                title.GetType().GetMethod("AddThemeFontSizeOverride")?.Invoke(title, new object[] { "font_size", 16 });
            }
            catch (Exception)
            {
            }

            Scene.AddChild(_list, title);
            order++;
            foreach (var entry in group.Stacks)
            {
                var locked = entry.Stack.IsLocked;
                var row = Scene.New("CheckBox");
                Scene.Set(row, "Text", LabelOf(entry.Stack));
                Scene.Set(row, "Disabled", locked);
                Scene.Set(row, "ButtonPressed", false);
                SetIcon(row, entry.Stack.Item);
                Scene.AddChild(_list, row);
                _rows.Add(new Row(Key(entry.Stack, entry.Index), row));
            }
        }
    }

    void Confirm()
    {
        try
        {
            ConfirmCore();
        }
        catch (Exception ex)
        {
            _log?.Line(ex.GetType().Name + " 失败");
        }
    }

    void ConfirmCore()
    {
        var catalog = _catalog ?? new MemberCatalog(Array.Empty<MemberFact>());
        var game = FindGame();
        var gameFound = game != null;
        var saveKnown = false;
        var saveLoaded = false;
        var offlineKnown = false;
        var offline = false;
        if (game != null)
        {
            saveKnown = TrySaveLoaded(game, out saveLoaded);
            offlineKnown = TryOffline(game, out offline);
        }

        var selected = new List<SlotView>();
        var bank = game is Game typed && saveLoaded ? FindBank(typed) : null;
        if (bank != null)
        {
            var chosen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in _rows)
            {
                if (Scene.Get(row.Box, "Disabled") is true)
                    continue;
                if (Scene.Get(row.Box, "ButtonPressed") is true)
                    chosen.Add(row.Id);
            }

            var index = 0;
            foreach (var stack in bank.Inventory.Stacks)
            {
                if (stack.IsPlaceholder && stack.Quantity <= 0)
                    continue;
                var id = Key(stack, index);
                index++;
                if (!chosen.Contains(id))
                    continue;
                bool locked;
                try
                {
                    locked = stack.IsLocked;
                }
                catch (Exception)
                {
                    _log?.Line("没卖：IsLocked 读不到");
                    return;
                }

                selected.Add(new SlotView(id, stack.Quantity, locked, stack.IsPlaceholder));
            }
        }

        var result = SellGate.Decide(catalog, new GateInput(gameFound, saveKnown, saveLoaded, offlineKnown, offline, selected));
        _log?.Line(result.Reason);
        if (_status != null)
            Scene.Set(_status, "Text", result.Reason);
        if (result.CallName != SellGate.SellItem || bank == null)
            return;

        var wanted = new HashSet<string>(result.Slots.Select(slot => slot.Id), StringComparer.Ordinal);
        var cursor = 0;
        foreach (var stack in bank.Inventory.Stacks.ToList())
        {
            if (stack.IsPlaceholder && stack.Quantity <= 0)
                continue;
            var id = Key(stack, cursor);
            cursor++;
            if (!wanted.Contains(id))
                continue;
            if (stack.IsLocked)
                continue;
            var before = stack.Quantity;
            try
            {
                var stats = bank.ItemSales.GetItemStats(stack.Item);
                bank.ItemSales.SellItem(stack.Item, stats, before);
            }
            catch (Exception ex)
            {
                _log?.Line("游戏拒绝该格，留下 " + ex.GetType().Name);
                continue;
            }

            if (stack.Quantity == before)
                _log?.Line("游戏拒绝该格，留下");
            else
                _log?.Line("调用 SellItem");
        }

        Refresh();
    }

    static bool SafeSaveLoaded(object? game)
    {
        try
        {
            return game != null && game.GetType().GetProperty("IsSaveLoaded")?.GetValue(game) is true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    static bool TrySaveLoaded(object? game, out bool loaded)
    {
        try
        {
            loaded = game != null && game.GetType().GetProperty("IsSaveLoaded")?.GetValue(game) is true;
            return true;
        }
        catch (Exception)
        {
            loaded = false;
            return false;
        }
    }

    static bool SafeOffline(object? game, out bool offline) => TryOffline(game, out offline);

    static bool TryOffline(object? game, out bool offline)
    {
        try
        {
            var flags = game?.GetType().GetProperty("Flags")?.GetValue(game);
            var property = flags?.GetType().GetProperty("IsOffline");
            if (property == null)
            {
                offline = false;
                return false;
            }

            offline = property.GetValue(flags) is true;
            return true;
        }
        catch (Exception)
        {
            offline = false;
            return false;
        }
    }

    static object? FindGame()
    {
        var loop = Scene.MainLoop();
        var root = loop?.GetType().GetProperty("Root")?.GetValue(loop);
        if (root == null)
            return null;
        var view = FindNode(root, "GameView", 0);
        if (view == null)
            return null;
        try
        {
            var game = view.GetType().GetProperty("Game", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(view);
            if (game != null)
                return game;
            return view.GetType().GetMethod("get_Game", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.Invoke(view, null);
        }
        catch (Exception)
        {
            return null;
        }
    }

    static object? FindNode(object node, string typeName, int depth)
    {
        if (depth > 100)
            return null;
        if (IsType(node, typeName))
            return node;
        foreach (var child in Scene.Children(node))
        {
            var found = FindNode(child, typeName, depth + 1);
            if (found != null)
                return found;
        }

        return null;
    }

    static bool IsType(object node, string typeName)
    {
        for (var type = node.GetType(); type != null; type = type.BaseType)
        {
            if (type.Name == typeName)
                return true;
        }

        return false;
    }

    static BankEntity? FindBank(Game game)
    {
        foreach (var entity in game.Entities.GetAllObjects())
        {
            if (entity is BankEntity bank)
                return bank;
        }

        return null;
    }

    static string Key(IReadonlyItemStack stack, int index)
    {
        string id;
        try
        {
            id = stack.Item.Id;
        }
        catch (Exception)
        {
            id = index.ToString();
        }

        return index + ":" + id;
    }

    static string LabelOf(IReadonlyItemStack stack)
    {
        string id;
        try
        {
            id = stack.Item.Id ?? "";
        }
        catch (Exception)
        {
            id = "";
        }

        string name;
        try
        {
            name = DisplayLogic.LocalizedText(stack.Item.DisplayName, id);
        }
        catch (Exception)
        {
            name = id.Length > 0 ? id : "物品";
        }

        var text = name + " × " + stack.Quantity;
        if (stack.IsLocked)
            text += " 锁定";
        return text;
    }

    static void SetIcon(object row, object item)
    {
        try
        {
            var icon = item.GetType().GetProperty("Icon")?.GetValue(item);
            if (icon != null)
                Scene.Set(row, "Icon", icon);
        }
        catch (Exception)
        {
        }
    }

    static List<string>? TagCategories(object item)
    {
        try
        {
            var tags = item.GetType().GetProperty("BankTags")?.GetValue(item) as System.Collections.IEnumerable;
            if (tags == null)
                return null;
            var result = new List<string>();
            foreach (var tag in tags)
                result.Add(TagCategoryKey(tag?.GetType().GetProperty("BankTag")?.GetValue(tag)));
            return result;
        }
        catch (Exception)
        {
            return null;
        }
    }

    static string TagCategoryKey(object? bankTag)
    {
        if (bankTag == null)
            return "";
        try
        {
            var displayName = bankTag.GetType().GetProperty("DisplayName")?.GetValue(bankTag);
            var text = DisplayLogic.LocalizedText(displayName, "");
            if (!string.IsNullOrWhiteSpace(text))
                return text;
        }
        catch (Exception)
        {
        }

        try
        {
            return bankTag.GetType().GetProperty("Id")?.GetValue(bankTag)?.ToString() ?? "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    sealed class Group(string key)
    {
        public string Key { get; } = key;
        public List<(IReadonlyItemStack Stack, int Index)> Stacks { get; } = new();
    }

    sealed class Row(string id, object box)
    {
        public string Id { get; } = id;
        public object Box { get; } = box;
    }
}

static class Scene
{
    public static object? MainLoop()
    {
        var godot = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(assembly => assembly.GetName().Name == "GodotSharp");
        var engine = godot?.GetType("Godot.Engine");
        return engine?.GetMethod("GetMainLoop", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null);
    }

    public static object New(string typeName)
    {
        var godot = AppDomain.CurrentDomain.GetAssemblies().First(assembly => assembly.GetName().Name == "GodotSharp");
        var type = godot.GetType("Godot." + typeName) ?? throw new MissingMemberException("Godot." + typeName);
        return Activator.CreateInstance(type) ?? throw new InvalidOperationException(typeName);
    }

    public static object Vector2(float x, float y)
    {
        var godot = AppDomain.CurrentDomain.GetAssemblies().First(assembly => assembly.GetName().Name == "GodotSharp");
        var type = godot.GetType("Godot.Vector2") ?? throw new MissingMemberException("Godot.Vector2");
        return Activator.CreateInstance(type, x, y) ?? throw new InvalidOperationException("Vector2");
    }

    public static object Color(float r, float g, float b, float a)
    {
        var godot = AppDomain.CurrentDomain.GetAssemblies().First(assembly => assembly.GetName().Name == "GodotSharp");
        var type = godot.GetType("Godot.Color") ?? throw new MissingMemberException("Godot.Color");
        return Activator.CreateInstance(type, r, g, b, a) ?? throw new InvalidOperationException("Color");
    }

    public static void Set(object target, string name, object? value)
        => target.GetType().GetProperty(name)?.SetValue(target, value);

    public static object? Get(object target, string name)
        => target.GetType().GetProperty(name)?.GetValue(target);

    public static void AddChild(object parent, object child)
        => InvokeOptional(parent, "AddChild", child);

    static void InvokeOptional(object target, string name, params object[] required)
    {
        var method = target.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .First(candidate => candidate.Name == name && candidate.GetParameters().Count(parameter => !parameter.HasDefaultValue) == required.Length);
        var parameters = method.GetParameters();
        var args = new object?[parameters.Length];
        for (var i = 0; i < required.Length; i++)
            args[i] = required[i];
        for (var i = required.Length; i < parameters.Length; i++)
            args[i] = parameters[i].HasDefaultValue ? parameters[i].DefaultValue : Type.Missing;
        method.Invoke(target, args);
    }

    public static void On(object target, string eventName, object receiver, string methodName)
    {
        var ev = target.GetType().GetEvent(eventName) ?? throw new MissingMemberException(eventName);
        var handler = Delegate.CreateDelegate(ev.EventHandlerType!, receiver, methodName);
        ev.AddEventHandler(target, handler);
    }

    public static void Call(object target, string name, params object[] args)
        => InvokeOptional(target, name, args);

    public static IEnumerable<object> Children(object parent)
    {
        var withInternal = parent.GetType().GetMethod("GetChildren", new[] { typeof(bool) });
        var value = withInternal != null
            ? withInternal.Invoke(parent, new object[] { true }) as System.Collections.IEnumerable
            : parent.GetType().GetMethod("GetChildren", Type.EmptyTypes)?.Invoke(parent, null) as System.Collections.IEnumerable;
        if (value == null)
            yield break;
        foreach (var child in value)
        {
            if (child != null)
                yield return child;
        }
    }
}
