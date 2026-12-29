# How RimSdk works

## The pieces

| | |
|---|---|
| `sdk/RimSdk.Mod.props/.targets` | MSBuild logic imported by every mod project |
| `src/RimSdk` → `artifacts/lib/RimSdk.dll` | authoring API (`RimSdk` namespace) + build engine (`RimSdk.Engine`), compiled against your game install |
| `src/RimSdk.Tool` → `artifacts/tool/rimsdk.dll` | CLI: vanilla catalog generator, `new`/`check`/`deploy`, engine host |

## One project, two compilations

A mod's `.csproj` imports `RimSdk.Mod.props` and `RimSdk.Mod.targets`. A normal `dotnet build`:

1. compiles **everything** (including `Definitions/**`) against the game's assemblies and `RimSdk.dll`
   into `bin/Debug/<Mod>.dll`. This is the *development* assembly, the one your IDE sees;
2. builds the same project again with `RimSdkShipBuild=true`. That build drops `Definitions/**` and the
   RimSdk reference and writes `bin/ship/Debug/<Mod>.dll`. This is the DLL that ships;
3. runs `rimsdk compile`, which evaluates the development assembly and packages the shipped one.

So RimSdk never ends up inside a mod, and code in `Source/` can't depend on build-time-only code by
accident: it wouldn't compile in step 2.

The package doesn't mention RimSdk anywhere either, and the shipped DLL contains neither your computer's
folder names nor the Git commit it was built from, both of which .NET writes into DLLs by default.

Both builds target .NET 10, which RimWorld 1.7 runs on. Game assemblies are referenced from your install
and never copied: `Assembly-CSharp.dll` (the game), `UnityStubs.dll` (the game's own implementation of the
`UnityEngine` API) and `Waylith.dll` (its engine).

## The headless game

RimSdk doesn't model RimWorld's XML rules from documentation. It runs RimWorld's actual code at build
time.

RimWorld 1.7 is an ordinary .NET 10 program, so its assemblies are used as they are. `GameLoadContext`
loads them, the RimSdk engine and the mod's development assembly into an isolated `AssemblyLoadContext`.
The game's native libraries (graphics, audio, Steam) are kept out on purpose, so that a build behaves the
same on every machine.

**Starting the engine.** `HeadlessRuntime` does what the game's launcher does before any game code runs:
the log system, the Unity compatibility runtime, the game's `Assets.zip` and the main thread. It creates no
window. `SilentAudio` stands in for the sound device: it finds sound files but doesn't play them.

**Loading the content.** `GameEnvironment` first points the game's save data and Mods folders into the
build's own work folder, so a build never touches your saves, settings or installation. It then writes a
`ModsConfig.xml` activating Core and every installed expansion, and follows the game's own
`PlayDataLoader.DoPlayLoad`: `ModLister`, `LoadedModManager.InitializeMods`, textures, `LoadModXML`,
`CombineIntoUnifiedXML`, `ApplyPatches`, `ParseAndProcessXML` (XML inheritance + deserialization),
`DefDatabase<T>.AddAllInMods`, cross references and `DefGenerator` (blueprints, corpses, meat, ...). The
official content (about 15,000 defs with all expansions) loads in about 2 seconds, and the game logs no
warnings or errors on the way.

A build stops there, before `ResolveReferences()`, so that vanilla defs still have the values from their
XML. `rimsdk check` runs the rest of the start-up too.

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
  which expansions it needs), or another mod's (`DefRefs.Named`). Anything else is an error. References to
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

1. registers the project as a content pack, so the game finds its types, textures and shaders, registers
   your nodes with the game's `XmlInheritance` and resolves them;
2. deserializes each def with `DirectXmlToObjectNew.DefFromNodeNew` and captures everything the game
   logs. The log is cleared before each step, so every message belongs to that def;
3. adds the defs to the `DefDatabase`s (replacing same-named vanilla defs, like the game does) and
   resolves cross references;
4. **round trip:** writes the loaded def again, and every value in the original XML must survive;
5. calls `ResolveReferences()` and the game's own `ConfigErrors()` for each def;
6. applies all patch operations to a copy of the unified vanilla XML with the game's `PatchOperation`
   classes, and reloads every patched def.

`rimsdk check <mod folder>` goes one step further, in a fresh process. It points the game's Mods
folder at the mod's parent folder, activates the mod, and starts the game's pipeline from scratch.
That covers About.xml, LoadFolders, loading the mod's DLL with `Assembly.LoadFrom`, Defs and Patches
from disk, textures, sounds, inheritance, cross references, `ResolveReferences()`, icons and
`ConfigErrors()`. The official content alone logs nothing, so every warning or error is about the mod. It
works for any mod, RimSdk or not. Mods built for RimWorld 1.6 get `UnityStubs.dll` in place of Unity's
assemblies, as in the game, but the .NET runtime doing the check lacks the other compatibility switches of
the game's own runtime, so a few old mods may fail here and still work in the game.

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

It is regenerated when the game version or the set of installed expansions changes.

## Conformance test

`rimsdk selftest` writes every vanilla def with `DefWriter`, loads the result with the game's loader
and writes it again. About 99% of the 15,000 defs come back identical. Nearly all of the rest have shader
parameters that are textures, which can't be turned back into a path once loaded. The test fails if a
vanilla def can't be loaded, on any writer exception, or below 95%. Run it after a game update to see
whether RimSdk still understands the game.
