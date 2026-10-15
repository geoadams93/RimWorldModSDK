using Verse;

namespace __NAMESPACE__
{
    /// <summary>Properties set in the def (see Definitions/Things.cs).</summary>
    public class CompProperties_ExampleInfo : CompProperties
    {
        public string message;

        public CompProperties_ExampleInfo()
        {
            compClass = typeof(CompExampleInfo);
        }
    }

    /// <summary>Shows the message in the inspect pane.</summary>
    public class CompExampleInfo : ThingComp
    {
        public CompProperties_ExampleInfo Props => (CompProperties_ExampleInfo)props;

        public override string CompInspectStringExtra() => "__MODNAME___ExampleInfo".Translate(Props.message);
    }
}
