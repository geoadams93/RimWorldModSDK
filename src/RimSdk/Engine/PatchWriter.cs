using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Xml;
using System.Xml.Linq;
using Verse;

namespace RimSdk.Engine
{
    /// <summary>
    /// Turns typed <see cref="PatchBuilder"/> entries into XML patch operations. Each def's operations are
    /// wrapped in a PatchOperationConditional on the def's existence (so patches to expansion or other
    /// mods' content are skipped when that content isn't loaded), and every "set" creates missing
    /// parent nodes itself, so it works whether the value is defined on the def or inherited.
    /// </summary>
    internal sealed class PatchWriter
    {
        private readonly ModBuilder _b;

        public PatchWriter(ModBuilder builder)
        {
            _b = builder;
        }

        /// <summary>Patch operations with the source location that declared them, in file order.</summary>
        public static readonly Dictionary<XElement, string> OperationLocations = new Dictionary<XElement, string>(ReferenceComparer<XElement>.Instance);

        public void WriteAll()
        {
            foreach (var (name, location, builder) in _b.Patches)
            {
                var root = new XElement("Patch");
                foreach (var entry in builder.Entries)
                {
                    var op = Write(entry, location);
                    if (op == null)
                        continue;
                    OperationLocations[op] = entry.Location ?? location;
                    root.Add(op);
                }
                if (root.HasElements)
                    _b.PatchFiles[name] = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
            }
        }

        private XElement Write(PatchEntry entry, string fallbackLocation)
        {
            var location = entry.Location ?? fallbackLocation;
            if (entry is RawPatchEntry raw)
            {
                try
                {
                    var el = XElement.Parse(raw.Xml);
                    if (el.Name != "Operation")
                    {
                        _b.Diag.Error(Codes.Patch, $"RawXml must be an <Operation> element, got <{el.Name}>.", location);
                        return null;
                    }
                    return el;
                }
                catch (XmlException ex)
                {
                    _b.Diag.Error(Codes.Patch, "RawXml is not valid XML: " + ex.Message, location);
                    return null;
                }
            }

            var dp = (DefPatchEntry)entry;
            var def = dp.Target;
            var info = _b.Classify(def);
            if (info.Kind == RefKind.Unknown)
            {
                _b.Diag.Error(Codes.Patch, $"Patch target {def.GetType().Name} '{def.defName}' is not a known def. Use Vanilla.* or DefRefs.Named<T>().", location);
                return null;
            }
            if (info.Kind == RefKind.Mod)
                _b.Diag.Warning(Codes.Patch, $"Patching '{def.defName}', which this mod declares itself; change its declaration instead.", location);

            var elementName = XmlTypeInfo.XmlTypeName(DefWriter.DatabaseType(def.GetType()));
            var defPath = $"Defs/{elementName}[defName=\"{def.defName}\"]";
            var ops = new List<XElement>();
            _b.Writer.BeginSubject($"patch of {def.defName}", location, new[] { "ludeon.rimworld", info.PackageId }.Where(p => p != null).Concat(_b.AvailablePackages(null)));
            foreach (var step in dp.Steps)
            {
                var stepOps = WriteStep(defPath, step, step.Location ?? location);
                if (stepOps != null)
                    ops.Add(stepOps);
            }
            if (ops.Count == 0)
                return null;
            return Op("Operation", "PatchOperationConditional",
                new XElement("xpath", defPath),
                Sequence("match", ops));
        }

        private XElement WriteStep(string defPath, PatchStep step, string location)
        {
            var path = step.Path;
            var leafField = path[path.Count - 1];
            var fullPath = defPath + "/" + string.Join("/", path.Select(f => f.Name));
            switch (step.Kind)
            {
                case PatchStepKind.Set:
                {
                    var value = _b.Writer.WriteValue(leafField.Name, leafField.FieldType, step.Value);
                    return SetOrCreate(defPath, path, value, path.Count);
                }
                case PatchStepKind.Remove:
                    return Op("li", "PatchOperationConditional",
                        new XElement("xpath", fullPath),
                        Op("match", "PatchOperationRemove", new XElement("xpath", fullPath)));
                case PatchStepKind.AddToList:
                {
                    var items = ((IEnumerable)step.Value).Cast<object>().ToList();
                    var listType = typeof(List<>).MakeGenericType(step.ValueType);
                    var list = (IList)Activator.CreateInstance(listType);
                    foreach (var i in items) list.Add(i);
                    var listEl = _b.Writer.WriteValue(leafField.Name, leafField.FieldType, list);
                    return Op("li", "PatchOperationConditional",
                        new XElement("xpath", fullPath),
                        Op("match", "PatchOperationAdd", new XElement("xpath", fullPath), new XElement("value", listEl.Elements())),
                        Rename(CreateChain(defPath, path, path.Count - 1, listEl), "nomatch"));
                }
                case PatchStepKind.RemoveFromList:
                {
                    var item = (Def)step.Value;
                    var itemPath = $"{fullPath}/li[text()=\"{item.defName}\"]";
                    return Op("li", "PatchOperationConditional",
                        new XElement("xpath", itemPath),
                        Op("match", "PatchOperationRemove", new XElement("xpath", itemPath)));
                }
                case PatchStepKind.SetListEntry:
                {
                    var listType = typeof(List<>).MakeGenericType(step.ValueType);
                    var list = (IList)Activator.CreateInstance(listType);
                    list.Add(step.Value);
                    var listEl = _b.Writer.WriteValue(leafField.Name, leafField.FieldType, list);
                    var entry = listEl.Elements().FirstOrDefault();
                    if (entry == null)
                        return null;
                    if (entry.Name == "li")
                    {
                        _b.Diag.Error(Codes.Patch, $"SetEntry: items of {leafField.Name} are <li> elements without a key; use Add() instead.", location);
                        return null;
                    }
                    var entryPath = fullPath + "/" + entry.Name.LocalName;
                    return Op("li", "PatchOperationConditional",
                        new XElement("xpath", entryPath),
                        Op("match", "PatchOperationReplace", new XElement("xpath", entryPath), new XElement("value", entry)),
                        Rename(CreateChain(defPath, path, path.Count, entry), "nomatch"));
                }
            }
            return null;
        }

        /// <summary>Replace the node at path[0..depth] if it exists, otherwise create it (and any missing parents).</summary>
        private XElement SetOrCreate(string defPath, List<FieldInfo> path, XElement leaf, int depth)
        {
            var xpath = defPath + "/" + string.Join("/", path.Take(depth).Select(f => f.Name));
            return Op("li", "PatchOperationConditional",
                new XElement("xpath", xpath),
                Op("match", "PatchOperationReplace", new XElement("xpath", xpath), new XElement("value", leaf)),
                Rename(CreateChain(defPath, path, depth - 1, leaf), "nomatch"));
        }

        /// <summary>
        /// Adds <paramref name="content"/> (the element for path[existingDepth]) below path[0..existingDepth),
        /// creating intermediate elements when they don't exist either.
        /// </summary>
        private XElement CreateChain(string defPath, List<FieldInfo> path, int existingDepth, XElement content)
        {
            if (existingDepth <= 0)
                return Op("li", "PatchOperationAdd", new XElement("xpath", defPath), new XElement("value", content));
            var parentPath = defPath + "/" + string.Join("/", path.Take(existingDepth).Select(f => f.Name));
            var wrapped = new XElement(path[existingDepth - 1].Name, content);
            return Op("li", "PatchOperationConditional",
                new XElement("xpath", parentPath),
                Op("match", "PatchOperationAdd", new XElement("xpath", parentPath), new XElement("value", content)),
                Rename(CreateChain(defPath, path, existingDepth - 1, wrapped), "nomatch"));
        }

        private static XElement Op(string element, string cls, params object[] content) =>
            new XElement(element, new XAttribute("Class", cls), content);

        private static XElement Sequence(string element, List<XElement> ops) =>
            ops.Count == 1 ? Rename(ops[0], element) : Op(element, "PatchOperationSequence", new XElement("operations", ops));

        private static XElement Rename(XElement el, string name)
        {
            el.Name = name;
            return el;
        }
    }
}
