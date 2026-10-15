using RimSdk;

namespace RejectedByGameMod.Definitions
{
    public sealed class About : ModManifest
    {
        public About()
        {
            PackageId = "rimsdk.tests.rejectedbygame";
            Name = "Rejected by the game (RimSdk test fixture)";
            Author = "RimSdk";
            Description = "Compiles and passes RimSdk's own checks, but the game's loader rejects it.";
        }
    }
}
