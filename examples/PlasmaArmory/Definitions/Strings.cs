using RimSdk;

namespace PlasmaArmory.Definitions
{
    public sealed class Strings : TranslationCollection
    {
        protected override void Define(Translations t)
        {
            t.Keyed("PlasmaArmory_Heat", "Coil heat: {0} / {1}");
            t.Keyed("PlasmaArmory_Overheated", "{0}'s {1} has overheated!");

            t.Language("German")
                .Keyed("PlasmaArmory_Heat", "Spulentemperatur: {0} / {1}")
                .Keyed("PlasmaArmory_Overheated", "{1} von {0} ist überhitzt!");
        }
    }
}
