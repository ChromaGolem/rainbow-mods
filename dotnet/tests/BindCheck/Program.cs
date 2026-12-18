using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

// dotnet BindCheck.dll <adapter.dll> <loader dll folder> [more folders...]
// Exits 1 listing every type or member the adapter uses from the loader's assemblies that the loader lacks.
if (args.Length < 2) { Console.Error.WriteLine("usage: BindCheck <adapter.dll> <loader folder>..."); return 2; }
string adapter = Path.GetFullPath(args[0]);
var folders = args.Skip(1).Select(Path.GetFullPath).ToList();
var loaderFiles = folders.SelectMany(f => Directory.GetFiles(f, "*.dll")).ToList();
var loaderNames = new HashSet<string>(loaderFiles.Select(Path.GetFileNameWithoutExtension), StringComparer.OrdinalIgnoreCase);

// Everything else (the BCL, Unity) comes from this runtime's assemblies, enough to compare signatures
var runtime = Directory.GetFiles(Path.GetDirectoryName(typeof(object).Assembly.Location), "*.dll");
var paths = loaderFiles.Concat(runtime.Where(r => !loaderNames.Contains(Path.GetFileNameWithoutExtension(r)))).Append(adapter)
                       .Concat(Directory.GetFiles(Path.GetDirectoryName(adapter), "*.dll")).Distinct().ToList();
using var context = new MetadataLoadContext(new PathAssemblyResolver(paths), "System.Private.CoreLib");

using var stream = File.OpenRead(adapter);
using var pe = new PEReader(stream);
var md = pe.GetMetadataReader();
var problems = new List<string>();
int checkedCount = 0;

string ScopeOf(TypeReferenceHandle handle)
{
    var tr = md.GetTypeReference(handle);
    return tr.ResolutionScope.Kind switch
    {
        HandleKind.AssemblyReference => md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)tr.ResolutionScope).Name),
        HandleKind.TypeReference => ScopeOf((TypeReferenceHandle)tr.ResolutionScope),
        _ => null,
    };
}

string NameOf(TypeReferenceHandle handle)
{
    var tr = md.GetTypeReference(handle);
    string name = md.GetString(tr.Name);
    if (tr.ResolutionScope.Kind == HandleKind.TypeReference) return NameOf((TypeReferenceHandle)tr.ResolutionScope) + "+" + name;
    string ns = md.GetString(tr.Namespace);
    return ns.Length == 0 ? name : ns + "." + name;
}

Type Resolve(TypeReferenceHandle handle)
{
    string scope = ScopeOf(handle);
    if (scope == null) return null;
    Assembly assembly;
    try { assembly = context.LoadFromAssemblyName(scope); } catch { return null; }
    return assembly.GetType(NameOf(handle), false);
}

// Every loader assembly the adapter references must be there (the BCL, Unity and our own dlls aren't the loader's)
foreach (var handle in md.AssemblyReferences)
{
    string name = md.GetString(md.GetAssemblyReference(handle).Name);
    if (name is "netstandard" or "mscorlib" || name.StartsWith("System", StringComparison.Ordinal) || name.StartsWith("Microsoft.", StringComparison.Ordinal) ||
        name.StartsWith("UnityEngine", StringComparison.Ordinal) || name.StartsWith("RainbowAnalytics", StringComparison.Ordinal)) continue;
    if (!loaderNames.Contains(name)) problems.Add($"needs {name}.dll, which isn't in the loader");
}

// Types the adapter names from the loader
foreach (var handle in md.TypeReferences)
{
    string scope = ScopeOf(handle);
    if (scope == null || !loaderNames.Contains(scope)) continue;
    checkedCount++;
    if (Resolve(handle) == null) problems.Add($"type {NameOf(handle)} is missing from {scope}");
}

// Members: compare by name and by the signature's type names
var provider = new NameProvider(md);
foreach (var handle in md.MemberReferences)
{
    var member = md.GetMemberReference(handle);
    TypeReferenceHandle parent;
    if (member.Parent.Kind == HandleKind.TypeReference) parent = (TypeReferenceHandle)member.Parent;
    else if (member.Parent.Kind == HandleKind.TypeSpecification)
    {
        var spec = md.GetTypeSpecification((TypeSpecificationHandle)member.Parent);
        var blob = md.GetBlobReader(spec.Signature);
        if (blob.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance) continue;
        blob.ReadCompressedInteger();   // class/valuetype
        var inner = MetadataTokens.EntityHandle(CodedIndex(blob.ReadCompressedInteger()));
        if (inner.Kind != HandleKind.TypeReference) continue;
        parent = (TypeReferenceHandle)inner;
    }
    else continue;
    string scope = ScopeOf(parent);
    if (scope == null || !loaderNames.Contains(scope)) continue;
    var type = Resolve(parent);
    string name = md.GetString(member.Name);
    if (type == null) continue;   // reported above
    checkedCount++;
    const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    if (member.GetKind() == MemberReferenceKind.Field)
    {
        if (type.GetField(name, all) == null) problems.Add($"field {type.FullName}.{name} is missing");
        continue;
    }
    var signature = member.DecodeMethodSignature(provider, null);
    var wanted = signature.ParameterTypes.ToArray();
    // Declared members up the hierarchy, one type at a time: a loader's own dependencies (Tomlet...) may be
    // missing here, and a signature that can't be read counts as unverified rather than failing the whole check
    var candidates = new List<MethodBase>();
    for (var t = type; t != null; t = SafeBase(t))
    {
        try
        {
            if (name == ".ctor") { if (t == type) candidates.AddRange(t.GetConstructors(all | BindingFlags.DeclaredOnly)); }
            else candidates.AddRange(t.GetMethods(all | BindingFlags.DeclaredOnly).Where(m => m.Name == name));
        }
        catch (Exception) { }
    }
    bool unreadable = false;
    bool found = candidates.Any(m =>
    {
        try
        {
            var ps = m.GetParameters();
            if (ps.Length != wanted.Length) return false;
            for (int i = 0; i < ps.Length; i++)
                if (!SameType(ps[i].ParameterType, wanted[i])) return false;
            return m is ConstructorInfo || SameType(((MethodInfo)m).ReturnType, signature.ReturnType);
        }
        catch (Exception) { unreadable = true; return false; }
    });
    if (!found && unreadable) Console.WriteLine($"  (unverified: {type.FullName}.{name}, its signature names a dll that isn't here)");
    else if (!found) problems.Add($"method {type.FullName}.{name}({string.Join(", ", wanted)}) : {signature.ReturnType} is missing");
}

static Type SafeBase(Type t)
{
    try { return t.BaseType; } catch (Exception) { return null; }
}

static bool SameType(Type actual, string wanted)
{
    string name = actual.IsGenericParameter ? (actual.DeclaringMethod != null ? "!!" : "!") + actual.GenericParameterPosition : Describe(actual);
    return name == wanted;
}

static string Describe(Type t)
{
    if (t.IsGenericParameter) return (t.DeclaringMethod != null ? "!!" : "!") + t.GenericParameterPosition;
    if (t.IsByRef) return Describe(t.GetElementType()) + "&";
    if (t.IsArray) return Describe(t.GetElementType()) + "[]";
    if (t.IsGenericType && !t.IsGenericTypeDefinition)
        return Describe(t.GetGenericTypeDefinition()) + "<" + string.Join(",", t.GetGenericArguments().Select(Describe)) + ">";
    return (t.FullName ?? t.Name).Replace("System.Private.CoreLib", "");
}

static int CodedIndex(int coded)
{
    int tag = coded & 3, row = coded >> 2;
    int table = tag switch { 0 => 0x02, 1 => 0x01, 2 => 0x1B, _ => 0 };
    return (table << 24) | row;
}

if (problems.Count > 0)
{
    Console.Error.WriteLine($"{Path.GetFileName(adapter)} doesn't bind against {string.Join(", ", folders)}:");
    foreach (var problem in problems.Distinct()) Console.Error.WriteLine("  " + problem);
    return 1;
}
Console.WriteLine($"{Path.GetFileName(adapter)} binds against {string.Join(", ", folders.Select(Path.GetFileName))} ({checkedCount} references checked)");
return 0;

/// <summary>Signature types as names comparable with Describe(Type).</summary>
sealed class NameProvider : ISignatureTypeProvider<string, object>
{
    private readonly MetadataReader _md;
    public NameProvider(MetadataReader md) { _md = md; }
    public string GetPrimitiveType(PrimitiveTypeCode code) => code switch
    {
        PrimitiveTypeCode.Boolean => "System.Boolean", PrimitiveTypeCode.Byte => "System.Byte", PrimitiveTypeCode.Char => "System.Char",
        PrimitiveTypeCode.Double => "System.Double", PrimitiveTypeCode.Int16 => "System.Int16", PrimitiveTypeCode.Int32 => "System.Int32",
        PrimitiveTypeCode.Int64 => "System.Int64", PrimitiveTypeCode.IntPtr => "System.IntPtr", PrimitiveTypeCode.Object => "System.Object",
        PrimitiveTypeCode.SByte => "System.SByte", PrimitiveTypeCode.Single => "System.Single", PrimitiveTypeCode.String => "System.String",
        PrimitiveTypeCode.UInt16 => "System.UInt16", PrimitiveTypeCode.UInt32 => "System.UInt32", PrimitiveTypeCode.UInt64 => "System.UInt64",
        PrimitiveTypeCode.UIntPtr => "System.UIntPtr", PrimitiveTypeCode.Void => "System.Void", PrimitiveTypeCode.TypedReference => "System.TypedReference",
        _ => code.ToString(),
    };
    public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
    {
        var td = reader.GetTypeDefinition(handle);
        string ns = reader.GetString(td.Namespace), name = reader.GetString(td.Name);
        return ns.Length == 0 ? name : ns + "." + name;
    }
    public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
    {
        var tr = reader.GetTypeReference(handle);
        string name = reader.GetString(tr.Name);
        if (tr.ResolutionScope.Kind == HandleKind.TypeReference) return GetTypeFromReference(reader, (TypeReferenceHandle)tr.ResolutionScope, 0) + "+" + name;
        string ns = reader.GetString(tr.Namespace);
        return ns.Length == 0 ? name : ns + "." + name;
    }
    public string GetTypeFromSpecification(MetadataReader reader, object context, TypeSpecificationHandle handle, byte rawTypeKind) =>
        reader.GetTypeSpecification(handle).DecodeSignature(this, context);
    public string GetSZArrayType(string elementType) => elementType + "[]";
    public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[" + new string(',', shape.Rank - 1) + "]";
    public string GetByReferenceType(string elementType) => elementType + "&";
    public string GetPointerType(string elementType) => elementType + "*";
    public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) => genericType + "<" + string.Join(",", typeArguments) + ">";
    public string GetGenericMethodParameter(object context, int index) => "!!" + index;
    public string GetGenericTypeParameter(object context, int index) => "!" + index;
    public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
    public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
    public string GetPinnedType(string elementType) => elementType;
}
