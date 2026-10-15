using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace RimSdk
{
    /// <summary>
    /// Keyed translation strings, written to <c>Languages/&lt;Language&gt;/Keyed/&lt;ClassName&gt;.xml</c>.
    /// Keys used from your code with <c>"Key".Translate()</c> are checked against the English set at build time.
    /// </summary>
    /// <example>
    /// <code>
    /// public sealed class Strings : TranslationCollection
    /// {
    ///     protected override void Define(Translations t)
    ///     {
    ///         t.Keyed("PlasmaWeapons_Overheated", "{0} has overheated!");
    ///         t.Language("German").Keyed("PlasmaWeapons_Overheated", "{0} ist überhitzt!");
    ///     }
    /// }
    /// </code>
    /// </example>
    public abstract class TranslationCollection
    {
        /// <summary>Declare the strings.</summary>
        protected internal abstract void Define(Translations t);
    }

    /// <summary>Collects keyed strings per language. The default language is English.</summary>
    public sealed class Translations
    {
        internal const string DefaultLanguage = "English";

        internal readonly Dictionary<string, LanguageStrings> Languages = new Dictionary<string, LanguageStrings>(StringComparer.Ordinal);

        /// <summary>Add an English string.</summary>
        public Translations Keyed(string key, string text, [CallerFilePath] string file = null, [CallerLineNumber] int line = 0)
        {
            Language(DefaultLanguage).Keyed(key, text, file, line);
            return this;
        }

        /// <summary>Strings for another language; <paramref name="folderName"/> is the game's language folder name (e.g. "German", "ChineseSimplified").</summary>
        public LanguageStrings Language(string folderName)
        {
            if (!Languages.TryGetValue(folderName, out var lang))
                Languages[folderName] = lang = new LanguageStrings(folderName);
            return lang;
        }
    }

    /// <summary>Keyed strings for one language.</summary>
    public sealed class LanguageStrings
    {
        internal readonly List<(string Key, string Text, string Location)> Entries = new List<(string, string, string)>();

        internal LanguageStrings(string folderName) { FolderName = folderName; }

        /// <summary>The game's language folder name.</summary>
        public string FolderName { get; }

        /// <summary>Add a string.</summary>
        public LanguageStrings Keyed(string key, string text, [CallerFilePath] string file = null, [CallerLineNumber] int line = 0)
        {
            Entries.Add((key, text, SourceLocation.Of(file, line)));
            return this;
        }
    }
}
