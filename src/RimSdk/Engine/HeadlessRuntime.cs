using System;
using System.IO;
using System.Reflection;
using Brutal.Logging;
using Microsoft.Extensions.Logging;
using Verse;
using Waylith.Assets;
using Waylith.Audio;
using Waylith.CLI;
using Waylith.Logging;
using Waylith.Runtime;
using Waylith.UnityCompat;

namespace RimSdk.Engine
{
    /// <summary>
    /// Starts the parts of the game's engine that its code needs before anything else runs (the log system, the
    /// Unity compatibility runtime and <see cref="UnityData"/>), without a window, graphics device or audio.
    /// Mirrors what the game's own launcher does in Program.InitLogger and Bootstrap.Initialize.
    /// </summary>
    internal static class HeadlessRuntime
    {
        public static void Start(string gameRoot, string saveData, string tempDir)
        {
            // Never touch the player's own Player.log.
            FileLog.Disabled = true;
            LogSystem.Initialize(builder => builder.SetMinimumLevel(LogLevel.Information).AddProvider(new LogRelay()));

            var runtime = new UnityRuntime(new WaylithRuntime());
            runtime.App.IsEditor = false;
            runtime.App.IsBatchMode = true;
            // What the game's launcher passes; the folder doesn't exist in 1.7, only its parent is used.
            runtime.ConfigurePaths(Path.Combine(gameRoot, "RimWorld_Data"), saveData, tempDir);
            // Shader sources and the base textures; the game code reads both while loading defs.
            AssetPackBoot.Open(runtime.App.DataPath, new NoCommandLine(), Path.Combine(gameRoot, "Assets.zip"));
            AudioBackend.Current = new SilentAudio();
            UnityData.CopyUnityData();
        }

        private sealed class NoCommandLine : ICommandLine
        {
            public string[] Args => Array.Empty<string>();
        }

        /// <summary>Hands everything the engine logs to <see cref="LogStream"/>, from which <see cref="Log"/> fills its queue.</summary>
        private sealed class LogRelay : ILoggerProvider
        {
            private static readonly Action<LogLevel, string, string, string> Publish =
                typeof(LogStream).GetMethod("Publish", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
                    ?.CreateDelegate<Action<LogLevel, string, string, string>>()
                ?? throw new MissingMethodException(typeof(LogStream).FullName, "Publish");

            public ILogger CreateLogger(string categoryName) => new Relay { Category = categoryName };

            public void Dispose() { }

            private sealed class Relay : ILogger
            {
                public string Category;

                public IDisposable BeginScope<TState>(TState state) => null;

                public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

                public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter) =>
                    Publish(logLevel, Category, formatter(state, exception), null);
            }
        }
    }
}
