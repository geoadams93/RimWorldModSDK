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
        /// <param name="opts">The tool's command line options by name, plus "mode".</param>
        /// <param name="devAssembly">The mod's development build ("build" mode only).</param>
        /// <param name="sourceMap">Where the mod's types and fields are declared (SourceMap in the tool).</param>
        /// <param name="output">Receives the diagnostics and results.</param>
        /// <returns>0, 1 for problems in the mod, 2 when RimSdk itself failed.</returns>
        public static int Run(IDictionary<string, string> opts, Assembly devAssembly, IDictionary<string, string> sourceMap, TextWriter output)
        {
            string Get(string key) => opts.TryGetValue(key, out var v) ? v : null;
            var mode = Get("mode");
            var options = new BuildOptions
            {
                GameRoot = Get("game"),
                ProjectDir = Get("project"),
                ShipAssemblyPath = Get("ship"),
                OutDir = Get("out"),
                WorkDir = Get("work") ?? throw new ArgumentException("missing option: work"),
                DevAssembly = devAssembly,
                SourceMap = sourceMap ?? new Dictionary<string, string>(),
                Verify = !opts.ContainsKey("no-verify"),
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
                    return PackageCheck.Run(options, Get("mod"), output);
                case "selftest":
                    return SelfTest.Run(options, output, int.TryParse(Get("limit"), out var limit) ? limit : int.MaxValue, Get("filter"));
                default:
                    output.WriteLine($"rimsdk: error RS9002: unknown engine mode '{mode}'");
                    return 2;
            }
        }
    }
}
