using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace BankBulkSell;

public sealed record MemberFact(string Name, string Kind, string DeclaringType, string Signature)
{
    public string Line => "找到了 " + Name + "，签名是 " + Kind + " " + DeclaringType + " " + Signature;
}

public sealed class MemberCatalog
{
    public static readonly string[] PointedNames =
    [
        "SellItem",
        "SellSelectedItems",
        "ItemSales",
        "SellItemOptions",
        "SellSelectedItemsOptions",
        "IsLocked",
        "存档已加载",
        "离线结算进行中",
    ];

    readonly List<MemberFact> _facts;

    public MemberCatalog(IReadOnlyList<MemberFact> facts) => _facts = facts.ToList();

    public IReadOnlyList<MemberFact> Facts => _facts;

    public MemberCatalog Without(string name) => new(_facts.Where(fact => fact.Name != name).ToList());

    public IEnumerable<MemberFact> Named(string name) => _facts.Where(fact => fact.Name == name);

    public string Format()
    {
        var lines = new List<string>();
        foreach (var name in PointedNames)
        {
            var found = _facts.Where(fact => fact.Name == name).ToList();
            if (found.Count == 0)
                lines.Add("没找到 " + name);
            else
                lines.AddRange(found.Select(fact => fact.Line));
        }

        return string.Join(Environment.NewLine, lines);
    }

    public static MemberCatalog ReadFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var provider = new SignatureNames();
        var decoder = new SignatureDecoder<string, object?>(provider, reader, null);
        var facts = new List<MemberFact>();
        foreach (var handle in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(handle);
            var shortName = reader.GetString(type.Name);
            var full = TypeFull(reader, handle);
            if (PointedNames.Contains(shortName) && IsVisible(type.Attributes))
                facts.Add(new MemberFact(shortName, "类型", full, TypeKind(type)));

            foreach (var methodHandle in type.GetMethods())
            {
                var method = reader.GetMethodDefinition(methodHandle);
                var methodName = reader.GetString(method.Name);
                if (!PointedNames.Contains(methodName))
                    continue;
                if ((method.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public)
                    continue;
                if (method.Attributes.HasFlag(MethodAttributes.SpecialName))
                    continue;
                facts.Add(new MemberFact(methodName, "方法", full, MethodSignature(reader, decoder, method)));
            }

            foreach (var propertyHandle in type.GetProperties())
            {
                var property = reader.GetPropertyDefinition(propertyHandle);
                var propertyName = reader.GetString(property.Name);
                var propertyType = PropertyType(reader, decoder, property);
                if (PointedNames.Contains(propertyName))
                    facts.Add(new MemberFact(propertyName, "属性", full, propertyType + " " + propertyName));
                if (propertyName == "IsSaveLoaded" && full == "GamesByMalcs.Melvor2.Game" && propertyType == "System.Boolean")
                    facts.Add(new MemberFact("存档已加载", "属性", full, propertyType + " IsSaveLoaded"));
                if (propertyName == "IsOffline"
                    && propertyType == "System.Boolean"
                    && (full == "GamesByMalcs.Melvor2.IGameFlags" || full == "GamesByMalcs.Melvor2.Game.GameFlags"))
                    facts.Add(new MemberFact("离线结算进行中", "属性", full, propertyType + " IsOffline"));
            }
        }

        return new MemberCatalog(facts);
    }

    static bool IsVisible(TypeAttributes attributes)
    {
        var visibility = attributes & TypeAttributes.VisibilityMask;
        return visibility is TypeAttributes.Public or TypeAttributes.NestedPublic;
    }

    static string TypeKind(TypeDefinition type)
    {
        if ((type.Attributes & TypeAttributes.ClassSemanticsMask) == TypeAttributes.Interface)
            return "接口";
        return "类";
    }

    static string TypeFull(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var type = reader.GetTypeDefinition(handle);
        var name = reader.GetString(type.Name);
        var declaring = type.GetDeclaringType();
        if (!declaring.IsNil)
            return TypeFull(reader, declaring) + "." + name;
        var space = reader.GetString(type.Namespace);
        return space.Length == 0 ? name : space + "." + name;
    }

    static string PropertyType(MetadataReader reader, SignatureDecoder<string, object?> decoder, PropertyDefinition property)
    {
        var getter = property.GetAccessors().Getter;
        if (getter.IsNil)
            return "签名未能读出";
        return ReturnType(reader, decoder, reader.GetMethodDefinition(getter));
    }

    static string ReturnType(MetadataReader reader, SignatureDecoder<string, object?> decoder, MethodDefinition method)
    {
        try
        {
            var blob = reader.GetBlobReader(method.Signature);
            return decoder.DecodeMethodSignature(ref blob).ReturnType;
        }
        catch (Exception)
        {
            return "签名未能读出";
        }
    }

    static string MethodSignature(MetadataReader reader, SignatureDecoder<string, object?> decoder, MethodDefinition method)
    {
        try
        {
            var blob = reader.GetBlobReader(method.Signature);
            var signature = decoder.DecodeMethodSignature(ref blob);
            var names = method.GetParameters()
                .Select(reader.GetParameter)
                .Where(parameter => parameter.SequenceNumber > 0)
                .OrderBy(parameter => parameter.SequenceNumber)
                .Select(parameter => reader.GetString(parameter.Name))
                .ToList();
            var parts = new List<string>();
            for (var i = 0; i < signature.ParameterTypes.Length; i++)
            {
                var parameterName = i < names.Count && names[i].Length > 0 ? names[i] : "arg" + i;
                parts.Add(signature.ParameterTypes[i] + " " + parameterName);
            }

            return signature.ReturnType + " " + reader.GetString(method.Name) + "(" + string.Join(", ", parts) + ")";
        }
        catch (Exception)
        {
            return "签名未能读出";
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
            var local = new SignatureDecoder<string, object?>(this, reader, genericContext);
            var blob = reader.GetBlobReader(spec.Signature);
            return local.DecodeType(ref blob, true);
        }

        static string Join(MetadataReader reader, StringHandle space, StringHandle name)
        {
            var typeName = reader.GetString(name).Replace('+', '.');
            var ns = reader.GetString(space);
            return ns.Length == 0 ? typeName : ns + "." + typeName;
        }
    }
}
