using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace RimSdk.Engine
{
    /// <summary>
    /// Entry point called by the <c>rimsdk</c> tool after it has loaded the headless game, this assembly
    /// and the mod's development build into an isolated load context.
    /// </summary>
    public static class EngineEntry
    {
        public static int Run(string[] args, Assembly devAssembly, IDictionary<string, string> sourceMap, TextWriter output)
        {
            var opts = Parse(args);
            string Get(string key) => opts.TryGetValue(key, out var v) ? v : null;
            var mode = Get("mode") ?? "build";
            var options = new BuildOptions
            {
                GameRoot = Get("game"),
                ProjectDir = Get("project"),
                ShipAssemblyPath = Get("ship"),
                OutDir = Get("out"),
                WorkDir = Get("work") ?? Path.Combine(Path.GetTempPath(), "rimsdk"),
                DevAssembly = devAssembly,
                SourceMap = sourceMap ?? new Dictionary<string, string>(),
                Verify = !opts.ContainsKey("no-verify"),
                LoadGame = !opts.ContainsKey("no-game"),
                Verbose = opts.ContainsKey("verbose"),
                UsesHarmony = opts.ContainsKey("uses-harmony"),
            };
            Directory.CreateDirectory(options.WorkDir);

            switch (mode)
            {
                case "build":
                {
                    var builder = new ModBuilder(options);
                    foreach (var code in (Get("nowarn") ?? "").Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
                        builder.Diag.Suppressed.Add(code.Trim());
                    return builder.Run(output);
                }
                case "check":
                    return PackageCheck.Run(options, Get("mod"), Get("baseline"), output);
                case "selftest":
                    return SelfTest.Run(options, output, int.TryParse(Get("limit"), out var limit) ? limit : int.MaxValue, Get("filter"));
                default:
                    output.WriteLine($"rimsdk: error RS9002: unknown engine mode '{mode}'");
                    return 2;
            }
        }

        private static Dictionary<string, string> Parse(string[] args)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--", StringComparison.Ordinal))
                    continue;
                var key = args[i].Substring(2);
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    result[key] = args[++i];
                else
                    result[key] = "true";
            }
            return result;
        }
    }
}
