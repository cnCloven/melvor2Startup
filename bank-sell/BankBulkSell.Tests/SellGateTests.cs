using System.Security.Cryptography;
using BankBulkSell;
using Xunit;

namespace BankBulkSell.Tests;

public sealed class SellGateTests
{
    static readonly string GameDll = @"C:\SteamLibrary\steamapps\common\Melvor Idle 2\data_GamesByMalcs.Melvor2_windows_x86_64\GamesByMalcs.Melvor2.dll";

    [Fact]
    public void RealCatalog_NamesEachPointedMember_AndDoesNotChangeTheDll()
    {
        var before = SHA256.HashData(File.ReadAllBytes(GameDll));
        var catalog = MemberCatalog.ReadFile(GameDll);
        var after = SHA256.HashData(File.ReadAllBytes(GameDll));
        Assert.Equal(before, after);
        var text = catalog.Format();
        foreach (var name in MemberCatalog.PointedNames)
            Assert.Contains("找到了 " + name + "，签名是", text);
        Assert.DoesNotContain("没找到", text);

        var two = new List<SlotView>
        {
            new("a", 4, false, false),
            new("b", 9, false, false),
        };
        var calls = new RecordingCaller();
        SellGate.Confirm(catalog, Ready(two), calls, _ => { });
        Assert.Equal(["a", "b"], calls.Items.Select(slot => slot.Id).ToArray());
        Assert.Equal(SellGate.SellItem, calls.CallName);
        Assert.Equal([4, 9], calls.Items.Select(slot => slot.Quantity).ToArray());
    }

    [Fact]
    public void MissingIsLocked_SellsNothing()
    {
        var catalog = MemberCatalog.ReadFile(GameDll).Without("IsLocked");
        var calls = new RecordingCaller();
        var lines = new List<string>();
        var selected = new List<SlotView>
        {
            new("locked", 2, true, false),
            new("open", 3, false, false),
        };
        SellGate.Confirm(catalog, Ready(selected), calls, lines.Add);
        Assert.Empty(calls.Items);
        Assert.Contains(lines, line => line.Contains("没找到 IsLocked", StringComparison.Ordinal));
    }

    [Fact]
    public void LockedSlot_IsSkipped_UnlockedSlot_IsSold()
    {
        var catalog = MemberCatalog.ReadFile(GameDll);
        var calls = new RecordingCaller();
        var selected = new List<SlotView>
        {
            new("locked", 5, true, false),
            new("open", 7, false, false),
        };
        SellGate.Confirm(catalog, Ready(selected), calls, _ => { });
        Assert.Equal(["open"], calls.Items.Select(slot => slot.Id).ToArray());
        Assert.Equal(7, calls.Items[0].Quantity);
    }

    [Fact]
    public void Offline_OrMainMenu_OrEmptySelection_DoesNotSell()
    {
        var catalog = MemberCatalog.ReadFile(GameDll);
        var slot = new List<SlotView> { new("open", 1, false, false) };
        var calls = new RecordingCaller();
        var lines = new List<string>();
        SellGate.Confirm(catalog, new GateInput(true, true, true, true, true, slot), calls, lines.Add);
        SellGate.Confirm(catalog, new GateInput(true, true, false, true, false, slot), calls, lines.Add);
        SellGate.Confirm(catalog, new GateInput(true, false, false, false, false, slot), calls, lines.Add);
        SellGate.Confirm(catalog, Ready(Array.Empty<SlotView>()), calls, lines.Add);
        Assert.Empty(calls.Items);
        Assert.Contains(lines, line => line.Contains("离线结算进行中", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("存档未加载", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("没有选定格子", StringComparison.Ordinal));
    }

    [Fact]
    public void GameNotFound_DoesNotSell()
    {
        var catalog = MemberCatalog.ReadFile(GameDll);
        var calls = new RecordingCaller();
        var lines = new List<string>();
        var selected = new List<SlotView> { new("open", 3, false, false) };
        SellGate.Confirm(catalog, new GateInput(false, true, true, true, false, selected), calls, lines.Add);
        Assert.Empty(calls.Items);
        Assert.Contains(lines, line => line.Contains("没找到游戏对象", StringComparison.Ordinal));
    }

    [Fact]
    public void GameFound_ButSaveNotLoaded_DoesNotSell()
    {
        var catalog = MemberCatalog.ReadFile(GameDll);
        var calls = new RecordingCaller();
        var lines = new List<string>();
        var selected = new List<SlotView> { new("open", 3, false, false) };
        SellGate.Confirm(catalog, new GateInput(true, true, false, true, false, selected), calls, lines.Add);
        Assert.Empty(calls.Items);
        Assert.Contains(lines, line => line.Contains("存档未加载", StringComparison.Ordinal));
    }

    [Fact]
    public void TwoSellItemMethods_SellsNothing()
    {
        var catalog = new MemberCatalog(
        [
            SlotLock(),
            SaveLoaded(),
            Offline(),
            SellItemFact("SellItem"),
            SellItemFact("SellItem"),
            new MemberFact("SellItemOptions", "类型", "GamesByMalcs.Melvor2.Entities.Bank.SellItemOptions", "类"),
            new MemberFact("SellSelectedItems", "方法", "GamesByMalcs.Melvor2.Components.ItemSales.ItemSaleComponent", "System.Void SellSelectedItems()"),
        ]);
        var calls = new RecordingCaller();
        var lines = new List<string>();
        SellGate.Confirm(catalog, Ready([new SlotView("a", 1, false, false)]), calls, lines.Add);
        Assert.Empty(calls.Items);
        Assert.Contains(lines, line => line.Contains("卡在 SellItem", StringComparison.Ordinal));
    }

    [Fact]
    public void SourceDoesNotTouchForbiddenMembers()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var files = Directory.GetFiles(root, "*.cs", SearchOption.TopDirectoryOnly);
        Assert.NotEmpty(files);
        var banned = new[] { "SellAnimal", "AddQuantity", "plans.json", "ActiveAction", "Interval", "TicksPerSecond", "MaxOfflineTime", "F9", "DebugMenu", "MainForm" };
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            foreach (var word in banned)
                Assert.DoesNotContain(word, text);
        }
    }

    static GateInput Ready(IReadOnlyList<SlotView> selected) => new(true, true, true, true, false, selected);

    static MemberFact SlotLock()
        => new("IsLocked", "属性", "GamesByMalcs.Melvor2.Components.Inventories.IReadonlyItemStack", "System.Boolean IsLocked");

    static MemberFact SaveLoaded()
        => new("存档已加载", "属性", "GamesByMalcs.Melvor2.Game", "System.Boolean IsSaveLoaded");

    static MemberFact Offline()
        => new("离线结算进行中", "属性", "GamesByMalcs.Melvor2.IGameFlags", "System.Boolean IsOffline");

    static MemberFact SellItemFact(string name)
        => new(name, "方法", "GamesByMalcs.Melvor2.Components.ItemSales.ItemSaleComponent", "System.Void SellItem(GamesByMalcs.Melvor2.Data.Items.Item item, GamesByMalcs.Melvor2.Components.ItemSales.ItemSaleComponentStats saleStats, System.Int32 quantity)");

    sealed class RecordingCaller : ISaleCaller
    {
        public List<SlotView> Items { get; } = new();
        public string? CallName { get; private set; }

        public void SellItem(SlotView slot)
        {
            CallName = SellGate.SellItem;
            Items.Add(slot);
        }

        public void SellSelectedItems(IReadOnlyList<SlotView> slots)
        {
            CallName = SellGate.SellSelectedItems;
            Items.AddRange(slots);
        }
    }
}
