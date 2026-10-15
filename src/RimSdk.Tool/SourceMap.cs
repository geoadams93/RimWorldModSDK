using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace RimSdk.Tool;

/// <summary>
/// Maps types and static fields of the mod's development assembly to source locations using its
/// portable PDB, so diagnostics point at the line that declared a def:
///   "T:Namespace.Type"        → location of the type
///   "F:Namespace.Type.field"  → location of the field's initializer
/// </summary>
public static class SourceMap
{
    private static readonly Dictionary<short, OpCode> OpCodesByValue = BuildOpCodes();

    private static Dictionary<short, OpCode> BuildOpCodes()
    {
        var map = new Dictionary<short, OpCode>();
        foreach (var f in typeof(OpCodes).GetFields())
            if (f.GetValue(null) is OpCode op)
                map[op.Value] = op;
        return map;
    }

    public static Dictionary<string, string> Build(string assemblyPath)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var stream = File.OpenRead(assemblyPath);
            using var pe = new PEReader(stream);
            var md = pe.GetMetadataReader();
            if (!pe.TryOpenAssociatedPortablePdb(assemblyPath, p => File.Exists(p) ? File.OpenRead(p) : null, out var provider, out _) || provider == null)
                return result;
            using (provider)
            {
                var pdb = provider.GetMetadataReader();
                foreach (var typeHandle in md.TypeDefinitions)
                {
                    var type = md.GetTypeDefinition(typeHandle);
                    var typeName = FullName(md, type);
                    (string Doc, int Line, int Col)? earliest = null;
                    foreach (var methodHandle in type.GetMethods())
                    {
                        var points = SequencePoints(pdb, methodHandle);
                        if (points.Count == 0)
                            continue;
                        var first = points[0];
                        if (earliest == null || (first.Doc == earliest.Value.Doc && first.Line < earliest.Value.Line))
                            earliest = (first.Doc, first.Line, first.Col);

                        var method = md.GetMethodDefinition(methodHandle);
                        if (md.GetString(method.Name) != ".cctor" || method.RelativeVirtualAddress == 0)
                            continue;
                        var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILReader();
                        foreach (var (offset, fieldToken) in StaticFieldStores(ref il))
                        {
                            var handle = MetadataTokens.EntityHandle(fieldToken);
                            if (handle.Kind != HandleKind.FieldDefinition)
                                continue;
                            var field = md.GetFieldDefinition((FieldDefinitionHandle)handle);
                            // The statement containing the store starts at the last visible sequence point at or before it.
                            (string Doc, int Line, int Col, int Offset)? sp = null;
                            foreach (var p in points)
                                if (p.Offset <= offset) sp = p;
                            if (sp != null)
                                result["F:" + typeName + "." + md.GetString(field.Name)] = $"{sp.Value.Doc}({sp.Value.Line},{sp.Value.Col})";
                        }
                    }
                    if (earliest != null)
                    {
                        result["T:" + typeName] = $"{earliest.Value.Doc}({earliest.Value.Line},{earliest.Value.Col})";
                        // Fields without an initializer have no IL: find their declaration in the type's file.
                        foreach (var fh in type.GetFields())
                        {
                            var fname = md.GetString(md.GetFieldDefinition(fh).Name);
                            var key = "F:" + typeName + "." + fname;
                            if (!result.ContainsKey(key) && FindDeclaration(earliest.Value.Doc, fname) is { } decl)
                                result[key] = $"{earliest.Value.Doc}({decl.Line},{decl.Col})";
                        }
                    }
                }
            }
        }
        catch (Exception)
        {
            // Diagnostics just won't carry source locations.
        }
        return result;
    }

    private static readonly Dictionary<string, string[]> FileCache = new();

    private static (int Line, int Col)? FindDeclaration(string file, string field)
    {
        if (!FileCache.TryGetValue(file, out var lines))
            FileCache[file] = lines = File.Exists(file) ? File.ReadAllLines(file) : Array.Empty<string>();
        var regex = new System.Text.RegularExpressions.Regex(@"^\s*(?:\[[^\]]*\]\s*)*(?:(?:public|private|internal|protected|static|readonly)\s+)+[\w<>\[\],.?\s]+?\b" + System.Text.RegularExpressions.Regex.Escape(field) + @"\s*(?:[;=])");
        for (int i = 0; i < lines.Length; i++)
        {
            var m = regex.Match(lines[i]);
            if (m.Success)
                return (i + 1, lines[i].IndexOf(field, StringComparison.Ordinal) + 1);
        }
        return null;
    }

    private static List<(string Doc, int Line, int Col, int Offset)> SequencePoints(MetadataReader pdb, MethodDefinitionHandle method)
    {
        var list = new List<(string, int, int, int)>();
        var info = pdb.GetMethodDebugInformation(method.ToDebugInformationHandle());
        if (info.SequencePointsBlob.IsNil)
            return list;
        foreach (var sp in info.GetSequencePoints())
        {
            if (sp.IsHidden || sp.Document.IsNil)
                continue;
            var doc = pdb.GetString(pdb.GetDocument(sp.Document).Name);
            list.Add((doc, sp.StartLine, sp.StartColumn, sp.Offset));
        }
        return list;
    }

    private static IEnumerable<(int Offset, int Token)> StaticFieldStores(ref BlobReader il)
    {
        var stores = new List<(int, int)>();
        while (il.RemainingBytes > 0)
        {
            int offset = il.Offset;
            short value = il.ReadByte();
            if (value == 0xFE)
                value = (short)(0xFE00 | il.ReadByte());
            if (!OpCodesByValue.TryGetValue(value, out var op))
                break;
            switch (op.OperandType)
            {
                case OperandType.InlineNone: break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar: il.ReadByte(); break;
                case OperandType.InlineVar: il.ReadInt16(); break;
                case OperandType.InlineI8:
                case OperandType.InlineR: il.ReadInt64(); break;
                case OperandType.InlineSwitch:
                    int n = il.ReadInt32();
                    for (int i = 0; i < n; i++) il.ReadInt32();
                    break;
                default:
                    int operand = il.ReadInt32();
                    if (op.Value == OpCodes.Stsfld.Value)
                        stores.Add((offset, operand));
                    break;
            }
        }
        return stores;
    }

    private static string FullName(MetadataReader md, TypeDefinition type)
    {
        var name = md.GetString(type.Name);
        var declaring = type.GetDeclaringType();
        if (!declaring.IsNil)
            return FullName(md, md.GetTypeDefinition(declaring)) + "+" + name;
        var ns = md.GetString(type.Namespace);
        return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
    }
}
