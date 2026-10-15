using System;
using Verse;

namespace RimSdk
{
    /// <summary>Services the build engine provides to authoring code while definitions are evaluated.</summary>
    internal interface IBuildHost
    {
        Def ResolveVanilla(Type defType, string defName, string requiredPackageId);
        Def Derive(Type defType, string parentName, string parentPackageId);
    }

    internal static class BuildHost
    {
        /// <summary>Set by the engine while a mod is being built; null in any other context.</summary>
        public static IBuildHost Current;
    }
}
