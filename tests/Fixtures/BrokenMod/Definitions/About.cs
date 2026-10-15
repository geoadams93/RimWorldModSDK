using RimSdk;

namespace BrokenMod.Definitions
{
    public sealed class About : ModManifest
    {
        public About()
        {
            PackageId = "rimsdk.tests.brokenmod";
            Name = "Broken mod (RimSdk test fixture)";
            Author = "RimSdk";
            Description = "Every mistake in here must be reported by the build.";
        }
    }
}
