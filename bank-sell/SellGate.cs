namespace BankBulkSell;

public sealed record SlotView(string Id, int Quantity, bool Locked, bool Placeholder);

public sealed record GateInput(bool GameFound, bool SaveLoadedKnown, bool SaveLoaded, bool OfflineKnown, bool Offline, IReadOnlyList<SlotView> Selected);

public sealed record GateResult(string? CallName, IReadOnlyList<SlotView> Slots, string Reason);

public static class SellGate
{
    public const string SellItem = "SellItem";
    public const string SellSelectedItems = "SellSelectedItems";

    public static GateResult Decide(MemberCatalog catalog, GateInput input)
    {
        if (!catalog.Named("IsLocked").Any(fact => fact.Kind == "属性" && IsSlotLock(fact.DeclaringType)))
            return None("没卖：没找到 IsLocked");
        if (!catalog.Named("存档已加载").Any(fact => fact.DeclaringType == "GamesByMalcs.Melvor2.Game"))
            return None("没卖：没找到 存档已加载");
        if (!catalog.Named("离线结算进行中").Any(fact => fact.Signature.Contains("IsOffline", StringComparison.Ordinal)))
            return None("没卖：没找到 离线结算进行中");
        if (!input.GameFound)
            return None("没卖：没找到游戏对象");
        if (!input.SaveLoadedKnown || !input.SaveLoaded)
            return None("没卖：存档未加载");
        if (!input.OfflineKnown)
            return None("没卖：离线结算读不到");
        if (input.Offline)
            return None("没卖：离线结算进行中");
        if (input.Selected.Count == 0)
            return None("没卖：没有选定格子");

        var selectedItems = catalog.Named(SellSelectedItems).Where(fact => fact.Kind == "方法").ToList();
        if (selectedItems.Count > 1)
            return None("没卖：卡在 SellSelectedItems");

        var sellItems = catalog.Named(SellItem).Where(fact => fact.Kind == "方法").ToList();
        var bulk = selectedItems.Count == 1
            && CanCarrySlots(selectedItems[0])
            && catalog.Named("SellSelectedItemsOptions").Any(fact => fact.Kind == "类型");
        if (bulk)
        {
            var slots = Unlocked(input.Selected);
            if (slots.Count == 0)
                return None("没卖：没有未锁定格子");
            return new GateResult(SellSelectedItems, slots, "调用 SellSelectedItems");
        }

        if (sellItems.Count > 1)
            return None("没卖：卡在 SellItem");
        if (sellItems.Count != 1)
            return None("没卖：卡在 SellItem");
        if (!CanSellFullQuantity(sellItems[0]))
            return None("没卖：卡在 SellItem");
        if (!catalog.Named("SellItemOptions").Any(fact => fact.Kind == "类型"))
            return None("没卖：卡在 SellItemOptions");

        var open = Unlocked(input.Selected);
        if (open.Count == 0)
            return None("没卖：没有未锁定格子");
        return new GateResult(SellItem, open, "调用 SellItem");
    }

    public static void Confirm(MemberCatalog catalog, GateInput input, ISaleCaller caller, Action<string> log)
    {
        var result = Decide(catalog, input);
        log(result.Reason);
        if (result.CallName == SellSelectedItems)
            caller.SellSelectedItems(result.Slots);
        else if (result.CallName == SellItem)
        {
            foreach (var slot in result.Slots)
                caller.SellItem(slot);
        }
    }

    static List<SlotView> Unlocked(IReadOnlyList<SlotView> selected)
        => selected.Where(slot => !slot.Locked && !slot.Placeholder && slot.Quantity > 0).ToList();

    static bool IsSlotLock(string declaringType)
        => declaringType is "GamesByMalcs.Melvor2.Components.Inventories.ItemStack"
            or "GamesByMalcs.Melvor2.Components.Inventories.IReadonlyItemStack";

    static bool CanCarrySlots(MemberFact method)
    {
        var signature = method.Signature;
        var open = signature.IndexOf('(');
        var close = signature.LastIndexOf(')');
        if (open < 0 || close <= open)
            return false;
        var parameters = signature[(open + 1)..close].Trim();
        if (parameters.Length == 0)
            return false;
        return parameters.Contains("[]", StringComparison.Ordinal)
            || parameters.Contains("IEnumerable", StringComparison.Ordinal)
            || parameters.Contains("IReadOnlyList", StringComparison.Ordinal)
            || parameters.Contains("ItemStack", StringComparison.Ordinal);
    }

    static bool CanSellFullQuantity(MemberFact method)
    {
        var signature = method.Signature;
        return signature.Contains("GamesByMalcs.Melvor2.Data.Items.Item ", StringComparison.Ordinal)
            && signature.Contains("ItemSaleComponentStats ", StringComparison.Ordinal)
            && signature.Contains("System.Int32 ", StringComparison.Ordinal)
            && signature.StartsWith("System.Void ", StringComparison.Ordinal);
    }

    static GateResult None(string reason) => new(null, Array.Empty<SlotView>(), reason);
}

public interface ISaleCaller
{
    void SellItem(SlotView slot);

    void SellSelectedItems(IReadOnlyList<SlotView> slots);
}
