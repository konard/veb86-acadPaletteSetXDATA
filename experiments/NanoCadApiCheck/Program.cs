using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

// Inspect mixed-mode host assemblies without loading native code. A successful compile alone
// misses HostMgd methods that display a NOT_IMPLEMENTED dialog (TeplovPrint-AutoCAD #3).
using var plugin = new PEReader(File.OpenRead(args[1]));
var metadata = plugin.GetMetadataReader();
var references = metadata.AssemblyReferences.Select(h => metadata.GetString(metadata.GetAssemblyReference(h).Name))
    .ToHashSet(StringComparer.OrdinalIgnoreCase);
var resources = metadata.ManifestResources.Select(h => metadata.GetString(metadata.GetManifestResource(h).Name))
    .ToHashSet(StringComparer.OrdinalIgnoreCase);
if (!resources.Contains("Embedded.NCalc.Core.dll") || !resources.Contains("ncadPaletteSetXDATA.g.resources"))
    throw new InvalidDataException("Missing embedded formula engine or WPF resources.");
if (references.Overlaps(new[] { "AcMgd", "AcDbMgd", "AcCoreMgd" }))
    throw new InvalidDataException("AutoCAD dependency in nanoCAD plugin.");

if (plugin.PEHeaders.CoffHeader.Machine != Machine.Amd64)
    throw new InvalidDataException("Expected an x64 plugin.");
var commands = new HashSet<string>();
foreach (var handle in metadata.CustomAttributes)
{
    var attribute = metadata.GetCustomAttribute(handle);
    if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
    var ctor = metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
    if (ctor.Parent.Kind != HandleKind.TypeReference) continue;
    var type = metadata.GetTypeReference((TypeReferenceHandle)ctor.Parent);
    if (metadata.GetString(type.Name) != "CommandMethodAttribute") continue;
    var data = metadata.GetBlobReader(attribute.Value);
    if (data.ReadUInt16() != 1) throw new InvalidDataException("Invalid command attribute.");
    commands.Add(data.ReadSerializedString()!);
}
foreach (var command in new[] { "XDATAPALETTE", "VELEC_SCHEMA_EDIT", "VELEC_SCHEMA_IMPORT", "VELEC_SCHEMA_EXPORT",
    "VELEC_TEMPLATE_APPLY", "VELEC_ITEM_ADD", "VELEC_ITEM_REMOVE_LAST", "VELEC_MIGRATE", "VELEC_CHECK" })
    if (!commands.Contains(command)) throw new InvalidDataException("Missing command " + command);

var used = new HashSet<string>();
foreach (var handle in metadata.MemberReferences)
{
    var member = metadata.GetMemberReference(handle);
    if (member.Parent.Kind != HandleKind.TypeReference) continue;
    var type = metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
    var ns = metadata.GetString(type.Namespace);
    if (ns.StartsWith("HostMgd.") || ns.StartsWith("Teigha."))
        used.Add(ns + "." + metadata.GetString(type.Name) + "." + metadata.GetString(member.Name));
}
foreach (var required in new[] { "HostMgd.Windows.PaletteSet.AddVisual", "HostMgd.Windows.PaletteSet.add_StateChanged",
    "Teigha.Runtime.CommandMethodAttribute..ctor", "HostMgd.EditorInput.Editor.SetImpliedSelection" })
    if (!used.Contains(required)) throw new InvalidDataException("Missing " + required);

foreach (var host in new[] { "hostmgd", "hostdbmgd" })
{
    if (!references.Contains(host) || resources.Contains("Embedded." + host + ".dll"))
        throw new InvalidDataException("Expected a compile-only reference to " + host);
    using var pe = new PEReader(File.OpenRead(Path.Combine(args[0], host + ".dll")));
    var md = pe.GetMetadataReader();
    var reference = metadata.AssemblyReferences.Select(metadata.GetAssemblyReference)
        .Single(r => metadata.GetString(r.Name).Equals(host, StringComparison.OrdinalIgnoreCase));
    Console.WriteLine($"{host} {reference.Version}");
    if (reference.Version != md.GetAssemblyDefinition().Version)
        throw new InvalidDataException("Wrong SDK version for " + host);
    var reports = md.MethodDefinitions.Where(h => md.GetString(md.GetMethodDefinition(h).Name) == "Report"
        && md.GetString(md.GetTypeDefinition(md.GetMethodDefinition(h).GetDeclaringType()).Name) == "Logger")
        .Select(h => BitConverter.GetBytes(MetadataTokens.GetToken(h))).ToArray();
    foreach (var handle in md.MethodDefinitions)
    {
        var method = md.GetMethodDefinition(handle);
        var type = md.GetTypeDefinition(method.GetDeclaringType());
        var name = md.GetString(type.Namespace) + "." + md.GetString(type.Name) + "." + md.GetString(method.Name);
        // Version 26 ships reference metadata only. Also reject known stubs there.
        if (!used.Contains(name)) continue;
        if (name == "HostMgd.EditorInput.Editor.get_IsQuiescent" || name.EndsWith("_DocumentCreationCanceled")
            || name == "HostMgd.ApplicationServices.Application.set_DisplayTextScreen")
            throw new InvalidDataException("Unsupported nanoCAD member " + name);
        if (method.RelativeVirtualAddress == 0 || (method.ImplAttributes & MethodImplAttributes.CodeTypeMask) != 0) continue;
        var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!;
        if (reports.Any(token => il.AsSpan().IndexOf(token) >= 0))
            throw new InvalidDataException("Host logger stub " + name);
    }
}
Console.WriteLine($"Checked {used.Count} nanoCAD member names and embedded resources in {args[1]}.");
