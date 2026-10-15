# How RimSdk works

## The pieces

| | |
|---|---|
| `sdk/RimSdk.Mod.props/.targets` | MSBuild logic imported by every mod project |
| `src/RimSdk` → `artifacts/lib/RimSdk.dll` | authoring API (`RimSdk` namespace) + build engine (`RimSdk.Engine`), compiled against your game install |
| `src/RimSdk.Tool` → `artifacts/tool/rimsdk.dll` | CLI: headless shim, vanilla catalog generator, `new`/`check`/`deploy`, engine host |

## One project, two compilations

A mod's `.csproj` imports `RimSdk.Mod.props` and `RimSdk.Mod.targets`. A normal `dotnet build`:

1. compiles **everything** (including `Definitions/**`) against the game's assemblies and `RimSdk.dll`
   into `bin/Debug/<Mod>.dll`. This is the *development* assembly, the one your IDE sees;
2. builds the same project again with `RimSdkShipBuild=true`. That build drops `Definitions/**` and the
   RimSdk reference and writes `bin/ship/Debug/<Mod>.dll`. This is the DLL that ships;
3. runs `rimsdk compile`, which evaluates the development assembly and packages the shipped one.

So RimSdk never ends up inside a mod, and code in `Source/` can't depend on build-time-only code by
accident: it wouldn't compile in step 2.

Both builds target .NET Framework 4.7.2, which is what RimWorld's Mono runtime runs. Modern C# works
(`sdk/Polyfills.cs` supplies `init`/`required` support). Game assemblies are referenced from your
install and never copied.

## The headless game

RimSdk doesn't model RimWorld's XML rules from documentation. It runs RimWorld's actual code at build
time.

**The shim.** The game's managed assemblies run on Unity, so `UnityEngine.*` is full of native methods
that don't exist outside the Unity player. `ShimBuilder` uses Mono.Cecil to make a copy of the game's
`Managed/` folder (cached in `%LOCALAPPDATA%/RimSdk/shim/<hash>`) in which:

* every native method (InternalCall, P/Invoke, or no IL body) gets a managed body returning a default
  value. Methods returning a `UnityEngine.Object` return an uninitialized instance. Unity's `==`
  operator treats that instance as null (Unity's "fake null"), but calling members on it doesn't
  throw `NullReferenceException`s;
* every static constructor in the game's code is split at each field initializer, and each part is
  wrapped in `try/catch`. A failing texture lookup in `BaseContent` leaves that one field null instead
  of making the whole type unusable.

**Booting.** `GameEnvironment` loads the shim, the RimSdk engine and the mod's development assembly into
an isolated `AssemblyLoadContext` on .NET 8. It then sets the few fields Unity normally initializes
(data paths, main thread), writes a `ModsConfig.xml` activating Core and every installed expansion,
and calls the game's own pipeline: `ModLister`, `LoadedModManager.InitializeMods`, `LoadModXML`,
`CombineIntoUnifiedXML`, `ApplyPatches`, `ParseAndProcessXML` (XML inheritance + deserialization),
`DefDatabase<T>.AddAllInMods` and `DirectXmlCrossRefLoader.ResolveAllWantedCrossReferences`. The
official content (about 13,000 defs with all expansions) loads in about 2 seconds.

## Evaluating definitions

While the engine runs, `BuildHost.Current` points to the environment:

* `Vanilla.Thing.Steel` (generated code calling `DefRefs.Vanilla<ThingDef>("Steel", ...)`) returns the
  real `ThingDef` from the `DefDatabase`.
* `Derive(parent, ...)` takes the parent's node after XML inheritance and deserializes it twice with
  the game's loader (without the def's own `PostLoad`, which only adds runtime defaults). One copy is
  handed to your lambda; the other is kept as the *baseline* for the diff.

The engine then reads every static def field of every `DefCollection`, calls `GenerateDefs()`, names
unnamed defs after their fields, and validates them.

## Writing XML

`DefWriter` serializes real game objects with the loader's rules, discovered by reflection over the
same metadata the loader uses:

* **Fields:** instance fields, public and private, base class first, skipping `[Unsaved]` ones and
  types the loader can't create (delegates, Unity objects, graphics).
* **Values** are written *relative to a fresh instance* of their runtime type, because that's what the
  loader starts from, so only differences appear. A `Class="..."` attribute is added when the runtime
  type differs from the field's type. Scalars use the formats `ParseHelper` reads (`1~5`,
  `(1, 2, 3)`, colors, flags as `A, B`, ...), and every formatted value is parsed back with
  `ParseHelper` to prove it round-trips.
* **Def references** are written as defNames. Each one is classified as the mod's own, vanilla (and
  from which expansion), or another mod's (`DefRefs.Named`). Anything else is an error. References to
  expansion content that isn't guaranteed to be present get `MayRequire` attributes.
* **Custom formats.** Types with a `LoadDataFromXmlCustom` method (stat modifiers, cost lists, skill
  requirements, ~60 more) have their own XML shape. RimSdk reads each loader's IL to find out which
  field becomes the element name and which the text. It recognizes the `RegisterObjectWantsCrossRef`
  and `XmlHelper.ParseElements` patterns and has dedicated writers for `DefHyperlink`,
  `ShaderParameter` and quest slate vars.
* **Derived defs** are written as a diff against the parent baseline, using XML inheritance's merge
  rules: text replaces, `<li>` items append (so extending a list writes only the new items, and
  changing it otherwise writes `Inherit="False"`), keyed entries merge by name, and child elements
  merge recursively.

## Verifying

With the XML written, `Verifier` replays what the game does with it:

1. registers your nodes with the game's `XmlInheritance` and resolves them;
2. deserializes each def with `DirectXmlToObjectNew.DefFromNodeNew` and captures everything the game
   logs. The log is cleared before each step, so every message belongs to that def;
3. adds the defs to the `DefDatabase`s (replacing same-named vanilla defs, like the game does) and
   resolves cross references;
4. **round trip:** writes the loaded def again, and every value in the original XML must survive;
5. calls `ResolveReferences()` and the game's own `ConfigErrors()` for each def;
6. applies all patch operations to a copy of the unified vanilla XML with the game's `PatchOperation`
   classes, and reloads every patched def.

Messages that only come from running without graphics (textures, shaders, materials) are filtered out.

`rimsdk check <mod folder>` goes one step further, in a fresh process. It points the game's Mods
folder at the mod's parent folder, activates the mod, and starts the game's pipeline from scratch.
That covers About.xml, LoadFolders, loading the mod's DLL with `Assembly.LoadFrom`, Defs and Patches
from disk, inheritance, cross references and `ConfigErrors()`. It reports every message that a cached
vanilla-only start doesn't also produce. It works for any mod, RimSdk or not.

## Source locations

The tool reads the development assembly's portable PDB. For each static field it finds the
`stsfld` in the static constructor and the sequence point before it, which is the line that declared
the def. Fields without initializers (`[DefOf]` fields) are found in the source file. Exceptions thrown
by your definitions are mapped to the first stack frame in your code. Diagnostics are printed as
`file(line,col): error RSxxxx: message`, MSBuild's canonical format, so IDEs list and link them.

## The vanilla catalog

When `RimSdk.dll` is built, `rimsdk catalog` scans `Data/*/Defs` of your install and writes
`obj/Vanilla.g.cs`:

* `Vanilla.<Type>.<defName>` for every def, typed by its def class, documented with its label and the
  expansion it requires;
* `Vanilla.Parents.<Type>.<Name>` for every named XML node (abstract parents and named concrete defs);
* `XmlSetters`: a `Set_<field>` extension method for every private field the loader can set on types
  reachable from defs.

It is regenerated when the game version changes.

## Conformance test

`rimsdk selftest` writes every vanilla def with `DefWriter`, loads the result with the game's loader
and writes it again. About 90% of the 13,000 defs come back byte-identical. The rest are explained:
the game's `PostLoad` adds defaults (extra elements), some vanilla references point at defs that no
longer exist, and texture-only shader parameters can't be recovered from a loaded texture. The test
fails on any writer exception or on a drop below 85%.
