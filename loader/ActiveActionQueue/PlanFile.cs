using System.Text.Json;
using System.Text.Json.Serialization;

namespace ActiveActionQueue;

public sealed class PlanItem
{
    public string ActionId { get; set; } = "";
    public StopSpec Stop { get; set; } = new();
}

public sealed class QueuePlan
{
    public bool Paused { get; set; }
    public int Index { get; set; }
    public List<PlanItem> Items { get; set; } = new();

    public QueuePlan Copy()
    {
        var copy = new QueuePlan { Paused = Paused, Index = Index };
        foreach (var item in Items)
        {
            copy.Items.Add(new PlanItem
            {
                ActionId = item.ActionId,
                Stop = new StopSpec
                {
                    Kind = item.Stop.Kind,
                    ItemOrCurrencyId = item.Stop.ItemOrCurrencyId,
                    Amount = item.Stop.Amount,
                    SkillId = item.Stop.SkillId,
                    Level = item.Stop.Level,
                    Count = item.Stop.Count,
                },
            });
        }

        return copy;
    }
}

public sealed record CatalogEntry(string Id, string Name);

public static class JsonPlan
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static void WriteAtomic(string path, string json)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, json);
        if (File.Exists(path))
            File.Replace(temporary, path, null);
        else
            File.Move(temporary, path);
    }
}

public static class PlanStore
{
    public static QueuePlan? Read(string path)
    {
        if (!File.Exists(path))
            return new QueuePlan();
        try
        {
            var plan = JsonSerializer.Deserialize<QueuePlan>(File.ReadAllText(path), JsonPlan.Options);
            if (plan == null)
                return null;
            plan.Items ??= new List<PlanItem>();
            foreach (var item in plan.Items)
                item.Stop ??= new StopSpec();
            return plan;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static void Write(string path, QueuePlan plan)
        => JsonPlan.WriteAtomic(path, JsonSerializer.Serialize(plan, JsonPlan.Options));
}

public static class CatalogStore
{
    sealed class FileShape
    {
        public List<CatalogEntry> Actions { get; set; } = new();
    }

    public static IReadOnlyList<CatalogEntry>? Read(string path)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            var file = JsonSerializer.Deserialize<FileShape>(File.ReadAllText(path), JsonPlan.Options);
            return file?.Actions ?? new List<CatalogEntry>();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static void Write(string path, IReadOnlyList<CatalogEntry> actions)
    {
        var json = JsonSerializer.Serialize(new FileShape { Actions = actions.ToList() }, JsonPlan.Options);
        JsonPlan.WriteAtomic(path, json);
    }
}

public sealed record EditResult(bool Ok, string? Error, QueuePlan? Plan)
{
    public static EditResult Fail(string error) => new(false, error, null);
    public static EditResult Done(QueuePlan plan) => new(true, null, plan);
}

public static class PlanEditor
{
    public static EditResult TryAdd(QueuePlan disk, IReadOnlyList<CatalogEntry>? catalog, string actionId, StopSpec stop)
    {
        if (catalog == null)
            return EditResult.Fail("游戏还没报出动作");
        if (catalog.All(entry => entry.Id != actionId))
            return EditResult.Fail("只能从名单里添加");
        if (!KnownKind(stop.Kind))
            return EditResult.Fail("停止条件不认识");
        var next = disk.Copy();
        next.Items.Add(new PlanItem { ActionId = actionId, Stop = stop });
        return EditResult.Done(next);
    }

    public static EditResult TryMove(QueuePlan disk, int index, int delta)
    {
        var target = index + delta;
        var firstFuture = disk.Index + 1;
        if (index < firstFuture || target < firstFuture || index >= disk.Items.Count || target >= disk.Items.Count)
            return EditResult.Fail("只能调整当前件之后的件");
        var next = disk.Copy();
        (next.Items[index], next.Items[target]) = (next.Items[target], next.Items[index]);
        return EditResult.Done(next);
    }

    public static QueuePlan Pause(QueuePlan disk)
    {
        var next = disk.Copy();
        next.Paused = true;
        return next;
    }

    public static QueuePlan Continue(QueuePlan disk)
    {
        var next = disk.Copy();
        next.Paused = false;
        return next;
    }

    static bool KnownKind(StopKind kind)
        => kind is StopKind.Quantity or StopKind.Level or StopKind.CraftCount or StopKind.BankFull;
}
