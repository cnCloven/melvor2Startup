using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;

namespace ActiveActionQueue;

public sealed record StartParameter(string Type, string Name);

public sealed record StartMember(string Name, string ReturnType, IReadOnlyList<StartParameter> Parameters)
{
    public string Signature
    {
        get
        {
            var args = string.Join(", ", Parameters.Select(p => p.Type + " " + p.Name));
            return ReturnType + " " + Name + "(" + args + ")";
        }
    }
}

public sealed record StartMemberDecision(bool MayCall, string Log, string? Signature);

public static class StartMemberGate
{
    public static StartMemberDecision Decide(IReadOnlyList<StartMember> candidates)
    {
        if (candidates.Count == 0)
            return new StartMemberDecision(false, "零个", null);
        if (candidates.Count == 1)
        {
            var signature = candidates[0].Signature;
            return new StartMemberDecision(true, signature, signature);
        }

        return new StartMemberDecision(false, string.Join(Environment.NewLine, candidates.Select(c => c.Signature)), null);
    }

    public static bool AllowsCall(StartMemberDecision decision, string signature)
        => decision.MayCall && decision.Signature == signature;
}

public static class StartMemberScanner
{
    public static IReadOnlyList<StartMember> ReadFile(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var provider = new SignatureNames();
        var decoder = new SignatureDecoder<string, object?>(provider, reader, null);
        var root = FindType(reader, "ActionComponent");
        if (root == null)
            return Array.Empty<StartMember>();
        var found = new List<StartMember>();
        foreach (var handle in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(handle);
            if (!DerivesFrom(reader, handle, root.Value))
                continue;
            foreach (var methodHandle in type.GetMethods())
            {
                var method = reader.GetMethodDefinition(methodHandle);
                var name = reader.GetString(method.Name);
                if (name != "TryStart")
                    continue;
                if ((method.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public)
                    continue;
                if (method.Attributes.HasFlag(MethodAttributes.SpecialName))
                    continue;
                var member = Describe(reader, decoder, method, name);
                if (member.ReturnType != "System.Boolean" || member.Parameters.Count != 0)
                    continue;
                found.Add(member);
            }
        }

        return found;
    }

    static TypeDefinitionHandle? FindType(MetadataReader reader, string name)
    {
        foreach (var handle in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(handle);
            if (reader.GetString(type.Name) == name)
                return handle;
        }

        return null;
    }

    static bool DerivesFrom(MetadataReader reader, TypeDefinitionHandle handle, TypeDefinitionHandle target)
    {
        var seen = new HashSet<TypeDefinitionHandle>();
        var current = handle;
        while (!current.IsNil && seen.Add(current))
        {
            if (current.Equals(target))
                return true;
            var type = reader.GetTypeDefinition(current);
            var baseRef = type.BaseType;
            if (baseRef.IsNil)
                return false;
            switch (baseRef.Kind)
            {
                case HandleKind.TypeDefinition:
                    current = (TypeDefinitionHandle)baseRef;
                    break;
                case HandleKind.TypeReference:
                    var reference = reader.GetTypeReference((TypeReferenceHandle)baseRef);
                    return reader.GetString(reference.Name) == reader.GetString(reader.GetTypeDefinition(target).Name);
                default:
                    return false;
            }
        }

        return false;
    }

    static StartMember Describe(MetadataReader reader, SignatureDecoder<string, object?> decoder, MethodDefinition method, string name)
    {
        MethodSignature<string> signature;
        try
        {
            var blob = reader.GetBlobReader(method.Signature);
            signature = decoder.DecodeMethodSignature(ref blob);
        }
        catch (Exception)
        {
            return new StartMember(name, "签名未能读出", Array.Empty<StartParameter>());
        }

        var names = method.GetParameters()
            .Select(reader.GetParameter)
            .Where(p => p.SequenceNumber > 0)
            .OrderBy(p => p.SequenceNumber)
            .Select(p => reader.GetString(p.Name))
            .ToList();
        var parameters = new List<StartParameter>();
        for (var i = 0; i < signature.ParameterTypes.Length; i++)
        {
            var parameterName = i < names.Count && names[i].Length > 0 ? names[i] : "arg" + i;
            parameters.Add(new StartParameter(signature.ParameterTypes[i], parameterName));
        }

        var returnType = signature.ReturnType.Length == 0 ? "签名未能读出" : signature.ReturnType;
        return new StartMember(name, returnType, parameters);
    }
}

sealed class SignatureNames : ISignatureTypeProvider<string, object?>
{
    public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode switch
    {
        PrimitiveTypeCode.Boolean => "System.Boolean",
        PrimitiveTypeCode.Byte => "System.Byte",
        PrimitiveTypeCode.SByte => "System.SByte",
        PrimitiveTypeCode.Char => "System.Char",
        PrimitiveTypeCode.Int16 => "System.Int16",
        PrimitiveTypeCode.UInt16 => "System.UInt16",
        PrimitiveTypeCode.Int32 => "System.Int32",
        PrimitiveTypeCode.UInt32 => "System.UInt32",
        PrimitiveTypeCode.Int64 => "System.Int64",
        PrimitiveTypeCode.UInt64 => "System.UInt64",
        PrimitiveTypeCode.Single => "System.Single",
        PrimitiveTypeCode.Double => "System.Double",
        PrimitiveTypeCode.IntPtr => "System.IntPtr",
        PrimitiveTypeCode.UIntPtr => "System.UIntPtr",
        PrimitiveTypeCode.Object => "System.Object",
        PrimitiveTypeCode.String => "System.String",
        PrimitiveTypeCode.Void => "System.Void",
        PrimitiveTypeCode.TypedReference => "System.TypedReference",
        _ => typeCode.ToString() ?? "未知",
    };

    public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
    {
        var type = reader.GetTypeDefinition(handle);
        return Join(reader, type.Namespace, type.Name);
    }

    public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
    {
        var type = reader.GetTypeReference(handle);
        return Join(reader, type.Namespace, type.Name);
    }

    public string GetSZArrayType(string elementType) => elementType + "[]";

    public string GetArrayType(string elementType, ArrayShape shape)
        => elementType + "[" + new string(',', Math.Max(0, shape.Rank - 1)) + "]";

    public string GetByReferenceType(string elementType) => elementType + "&";

    public string GetPointerType(string elementType) => elementType + "*";

    public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments)
    {
        var tick = genericType.IndexOf('`');
        var name = tick >= 0 ? genericType[..tick] : genericType;
        return name + "<" + string.Join(", ", typeArguments) + ">";
    }

    public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index;

    public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index;

    public string GetFunctionPointerType(MethodSignature<string> signature) => "函数指针";

    public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;

    public string GetPinnedType(string elementType) => elementType;

    public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind)
    {
        var spec = reader.GetTypeSpecification(handle);
        var decoder = new SignatureDecoder<string, object?>(this, reader, genericContext);
        var blob = reader.GetBlobReader(spec.Signature);
        return decoder.DecodeType(ref blob, true);
    }

    static string Join(MetadataReader reader, StringHandle space, StringHandle name)
    {
        var typeName = reader.GetString(name).Replace('+', '.');
        var ns = reader.GetString(space);
        return ns.Length == 0 ? typeName : ns + "." + typeName;
    }
}

public static class InspectionLog
{
    public static string Format(StartMemberDecision start, StopMemberMatch stop)
    {
        var text = new StringBuilder();
        text.Append("开始成员候选").Append(Environment.NewLine).Append(start.Log);
        text.Append(Environment.NewLine).Append(stop.Log);
        if (!start.MayCall || !stop.Ok)
            text.Append(Environment.NewLine).Append("停止驱动");
        return text.ToString();
    }
}
