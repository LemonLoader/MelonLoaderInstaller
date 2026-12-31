using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace MelonLoader.Installer.Core.Mods;

/// <summary>
/// What a .dll says about itself, read without loading it.
/// </summary>
/// <param name="Folder">Where it belongs: Plugins for a MelonPlugin, UserLibs for one that isn't a melon, otherwise Mods.</param>
public sealed record ModAssembly(string Folder, string? Name, string? Version, string? Author)
{
    public bool IsMelon => Folder != ModLayout.LibrariesFolder;

    public static ModAssembly Read(Stream dll)
    {
        ModAssembly library = new(ModLayout.LibrariesFolder, null, null, null);
        try
        {
            using PEReader pe = new(dll, PEStreamOptions.LeaveOpen);
            if (!pe.HasMetadata)
                return library;
            MetadataReader reader = pe.GetMetadataReader();
            library = library with { Version = reader.GetAssemblyDefinition().Version.ToString() };

            foreach (CustomAttributeHandle handle in reader.GetAssemblyDefinition().GetCustomAttributes())
            {
                CustomAttribute attribute = reader.GetCustomAttribute(handle);
                if (attribute.Constructor.Kind != HandleKind.MemberReference)
                    continue;
                EntityHandle parent = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
                if (parent.Kind != HandleKind.TypeReference)
                    continue;

                string name = reader.GetString(reader.GetTypeReference((TypeReferenceHandle)parent).Name);
                if (name is not ("MelonInfoAttribute" or "MelonModInfoAttribute" or "MelonPluginInfoAttribute"))
                    continue;

                // The first argument is the melon's type, stored by name
                object?[] arguments = Arguments(attribute);
                bool plugin = name == "MelonPluginInfoAttribute"
                    || name == "MelonInfoAttribute" && IsPlugin(reader, (arguments.ElementAtOrDefault(0) as string ?? "").Split(',')[0]);
                (string? version, string? author) = VersionAndAuthor(arguments);
                return new(plugin ? ModLayout.PluginsFolder : ModLayout.ModsFolder, NotEmpty(arguments.ElementAtOrDefault(1)), version ?? library.Version, author);
            }
            return library;
        }
        catch (BadImageFormatException)
        {
            return library; // native library
        }
    }

    // (type, name, "1.2.3", author, ...) or (type, name, 1, 2, 3, ["beta",] author, link)
    private static (string? Version, string? Author) VersionAndAuthor(object?[] arguments)
    {
        if (arguments.ElementAtOrDefault(2) is not int)
            return (NotEmpty(arguments.ElementAtOrDefault(2)), NotEmpty(arguments.ElementAtOrDefault(3)));

        string version = string.Join('.', arguments.Skip(2).TakeWhile(a => a is int));
        object?[] rest = arguments.Skip(2).SkipWhile(a => a is int).ToArray();
        return rest.Length > 2 ? (version + rest[0], NotEmpty(rest[1])) : (version, NotEmpty(rest.ElementAtOrDefault(0)));
    }

    private static string? NotEmpty(object? value) => value is string { Length: > 0 } text ? text.Trim() : null;

    private static object?[] Arguments(CustomAttribute attribute)
    {
        try
        {
            return attribute.DecodeValue(new TypeNames()).FixedArguments.Select(a => a.Value).ToArray();
        }
        catch (Exception ex) when (ex is BadImageFormatException or NotSupportedException)
        {
            return [];
        }
    }

    private static bool IsPlugin(MetadataReader reader, string typeName)
    {
        foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
        {
            TypeDefinition type = reader.GetTypeDefinition(handle);
            string ns = reader.GetString(type.Namespace), name = reader.GetString(type.Name);
            if ((ns.Length == 0 ? name : $"{ns}.{name}") != typeName || type.BaseType.Kind != HandleKind.TypeReference)
                continue;
            return reader.GetString(reader.GetTypeReference((TypeReferenceHandle)type.BaseType).Name) == "MelonPlugin";
        }
        return false;
    }

    // Types only matter as names here
    private sealed class TypeNames : ICustomAttributeTypeProvider<string>
    {
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();
        public string GetSystemType() => "System.Type";
        public string GetSZArrayType(string elementType) => elementType + "[]";
        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => reader.GetString(reader.GetTypeDefinition(handle).Name);
        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            TypeReference type = reader.GetTypeReference(handle);
            return $"{reader.GetString(type.Namespace)}.{reader.GetString(type.Name)}";
        }
        public string GetTypeFromSerializedName(string name) => name;
        public PrimitiveTypeCode GetUnderlyingEnumType(string type) => throw new NotSupportedException();
        public bool IsSystemType(string type) => type == "System.Type";
    }
}
