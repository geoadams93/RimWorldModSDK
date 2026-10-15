using RimSdk;

namespace __NAMESPACE__.Definitions
{
    /// <summary>Keyed translations (Languages/English/Keyed/Strings.xml).</summary>
    public sealed class Strings : TranslationCollection
    {
        protected override void Define(Translations t)
        {
            t.Keyed("__MODNAME___ExampleInfo", "Note: {0}");
        }
    }
}
