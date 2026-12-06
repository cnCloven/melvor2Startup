using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace ActiveActionQueue;

public sealed record StopMember(string Name, string DeclaringType, string Signature);

public sealed record StopMemberMatch(bool Ok, string Log);

public static class StopMemberGate
{
    public static readonly string[] Required = ["SetStopCondition", "StopConditionMetHandler", "ActiveActions"];

    public static StopMemberMatch Match(IReadOnlyList<StopMember> found)
    {
        var lines = new List<string>();
        var ok = true;
        foreach (var name in Required)
        {
            var hits = found.Where(member => member.Name == name).ToList();
            if (hits.Count != 1)
            {
                ok = false;
                lines.Add(hits.Count == 0
                    ? "停止成员对不上，缺少 " + name + "，失败"
                    : "停止成员对不上，" + name + " 不止一个，失败");
                foreach (var hit in hits)
                    lines.Add(hit.DeclaringType + " " + hit.Signature);
                continue;
            }

            lines.Add(hits[0].Name + " 类型 " + hits[0].DeclaringType + " 签名 " + hits[0].Signature);
        }

        return new StopMemberMatch(ok, string.Join(Environment.NewLine, lines));
    }
}

public static class StopMemberScanner
{
    public static IReadOnlyList<StopMember> ReadFile(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var provider = new SignatureNames();
        var decoder = new SignatureDecoder<string, object?>(provider, reader, null);
        var found = new List<StopMember>();
        foreach (var handle in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(handle);
            var declaring = DeclaringName(reader, type);
            foreach (var methodHandle in type.GetMethods())
            {
                var method = reader.GetMethodDefinition(methodHandle);
                var name = reader.GetString(method.Name);
                if (name is not ("SetStopCondition" or "StopConditionMetHandler"))
                    continue;
                found.Add(new StopMember(name, declaring, MethodSignature(reader, decoder, method, name)));
            }

            foreach (var propertyHandle in type.GetProperties())
            {
                var property = reader.GetPropertyDefinition(propertyHandle);
                var name = reader.GetString(property.Name);
                if (name != "ActiveActions")
                    continue;
                found.Add(new StopMember(name, declaring, PropertySignature(decoder, property, name)));
            }
        }

        return found;
    }

    static string MethodSignature(MetadataReader reader, SignatureDecoder<string, object?> decoder, MethodDefinition method, string name)
    {
        try
        {
            var blob = reader.GetBlobReader(method.Signature);
            var signature = decoder.DecodeMethodSignature(ref blob);
            var names = method.GetParameters()
                .Select(reader.GetParameter)
                .Where(p => p.SequenceNumber > 0)
                .OrderBy(p => p.SequenceNumber)
                .Select(p => reader.GetString(p.Name))
                .ToList();
            var parts = new List<string>();
            for (var i = 0; i < signature.ParameterTypes.Length; i++)
            {
                var parameterName = i < names.Count && names[i].Length > 0 ? names[i] : "arg" + i;
                parts.Add(signature.ParameterTypes[i] + " " + parameterName);
            }

            return signature.ReturnType + " " + name + "(" + string.Join(", ", parts) + ")";
        }
        catch (Exception)
        {
            return "签名未能读出";
        }
    }

    static string PropertySignature(SignatureDecoder<string, object?> decoder, PropertyDefinition property, string name)
    {
        try
        {
            var signature = property.DecodeSignature(new SignatureNames(), (object?)null);
            return signature.ReturnType + " " + name;
        }
        catch (Exception)
        {
            return "签名未能读出";
        }
    }

    static string DeclaringName(MetadataReader reader, TypeDefinition type)
    {
        var name = reader.GetString(type.Name);
        var space = reader.GetString(type.Namespace);
        return space.Length == 0 ? name : space + "." + name;
    }
}

public enum StopKind
{
    Quantity,
    Level,
    CraftCount,
    BankFull,
}

public sealed class StopSpec
{
    public StopKind Kind { get; set; }
    public string? ItemOrCurrencyId { get; set; }
    public long? Amount { get; set; }
    public string? SkillId { get; set; }
    public int? Level { get; set; }
    public int? Count { get; set; }

    public string Summary() => Kind switch
    {
        StopKind.Quantity => "数量 " + ItemOrCurrencyId + " " + Amount,
        StopKind.Level => "等级 " + SkillId + " " + Level,
        StopKind.CraftCount => "制作次数 " + Count,
        StopKind.BankFull => "银行满",
        _ => Kind.ToString(),
    };
}

public sealed class GameStopHand
{
    public required Func<StopSpec, bool> SetStopCondition { get; init; }
    public required Func<StopSpec, bool> SetStopGoal { get; init; }
    public required Func<StopSpec, bool> SetBankFull { get; init; }

    public string? Route(StopKind kind) => kind switch
    {
        StopKind.Quantity => "SetStopCondition",
        StopKind.Level => "SetStopCondition",
        StopKind.CraftCount => "SetStopGoal",
        StopKind.BankFull => "StopActionOnBankFull",
        _ => null,
    };

    public bool TryHand(StopSpec stop)
    {
        if (Route(stop.Kind) == null)
            return false;
        return stop.Kind switch
        {
            StopKind.Quantity => SetStopCondition(stop),
            StopKind.Level => SetStopCondition(stop),
            StopKind.CraftCount => SetStopGoal(stop),
            StopKind.BankFull => SetBankFull(stop),
            _ => false,
        };
    }
}
