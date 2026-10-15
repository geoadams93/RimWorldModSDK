using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RimSdk.Engine
{
    internal enum Severity { Info, Warning, Error }

    internal sealed class Diagnostic
    {
        public Severity Severity;
        public string Code;
        public string Message;
        public string Location;
    }

    /// <summary>
    /// Diagnostic codes. Printed in MSBuild's canonical format so they show up in the IDE error list,
    /// linked to the line that declared the def.
    /// </summary>
    internal static class Codes
    {
        public const string Manifest = "RS1001";
        public const string ManifestValue = "RS1002";
        public const string DefInitFailed = "RS2001";
        public const string NullDef = "RS2002";
        public const string DuplicateDef = "RS2003";
        public const string InvalidDefName = "RS2004";
        public const string UnregisteredDef = "RS2005";
        public const string ExpansionContent = "RS2006";
        public const string OverridesVanilla = "RS2007";
        public const string Unserializable = "RS2008";
        public const string ParentNotFound = "RS2009";
        public const string TextureMissing = "RS2010";
        public const string DefOfMismatch = "RS2011";
        public const string GenerateFailed = "RS2012";
        public const string GameLoadError = "RS3001";
        public const string CrossRefError = "RS3002";
        public const string ConfigError = "RS3003";
        public const string RoundTrip = "RS3004";
        public const string Patch = "RS4001";
        public const string Package = "RS4101";
        public const string Translation = "RS5001";
        public const string MissingTranslation = "RS5002";
        public const string Environment = "RS9001";
        public const string Internal = "RS9002";
    }

    internal sealed class Diagnostics
    {
        private readonly List<Diagnostic> _items = new List<Diagnostic>();
        private readonly HashSet<string> _seen = new HashSet<string>();

        public IReadOnlyList<Diagnostic> Items => _items;
        public bool HasErrors => _items.Any(d => d.Severity == Severity.Error);
        public int ErrorCount => _items.Count(d => d.Severity == Severity.Error);
        public int WarningCount => _items.Count(d => d.Severity == Severity.Warning);

        /// <summary>When set, warnings of these codes are dropped (rimsdk --nowarn).</summary>
        public HashSet<string> Suppressed { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public void Error(string code, string message, string location = null) => Add(Severity.Error, code, message, location);
        public void Warning(string code, string message, string location = null) => Add(Severity.Warning, code, message, location);
        public void Info(string code, string message, string location = null) => Add(Severity.Info, code, message, location);

        public void Add(Severity severity, string code, string message, string location)
        {
            if (severity != Severity.Error && Suppressed.Contains(code))
                return;
            var key = severity + "|" + code + "|" + message + "|" + location;
            if (!_seen.Add(key))
                return;
            _items.Add(new Diagnostic { Severity = severity, Code = code, Message = message, Location = location });
        }

        public void Print(TextWriter writer, bool verbose)
        {
            foreach (var d in _items)
            {
                if (d.Severity == Severity.Info && !verbose)
                    continue;
                var origin = string.IsNullOrEmpty(d.Location) ? "rimsdk" : d.Location;
                // "info" is not an MSBuild category, so those lines are shown as plain build output.
                var category = d.Severity == Severity.Error ? "error" : d.Severity == Severity.Warning ? "warning" : "info";
                // MSBuild canonical error format: origin: category code: text. Keep messages single-line.
                var msg = d.Message.Replace("\r", "").Replace("\n", " | ");
                writer.WriteLine($"{origin}: {category} {d.Code}: {msg}");
            }
        }
    }
}
