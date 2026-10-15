using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace RimSdk.Tool;

/// <summary>
/// Produces a "headless" copy of the game's managed assemblies that can run inside a plain
/// .NET process (no Unity player):
///   * every native (InternalCall / P/Invoke) method gets a managed body that returns a default
///     value. Methods returning UnityEngine.Object subclasses return an uninitialised instance,
///     which Unity's overloaded == treats as null ("fake null") but which does not throw
///     NullReferenceExceptions when member methods are called on it.
///   * every static constructor in game code is split per field initialiser and each part is
///     wrapped in try/catch, so one failed texture lookup does not poison the whole type.
///   * a short list of graphics helpers is stubbed out.
/// The copies are cached per game build, so this cost is only paid once.
/// </summary>
public static class ShimBuilder
{
    // Bump when the rewriting rules change so stale caches are rebuilt.
    private const int ShimVersion = 5;

    public static int Version => ShimVersion;

    private static readonly HashSet<string> StubbedGameMethods = new()
    {
        "Verse.ShaderUtility::SupportsMaskTex",
    };

    /// <summary>RIMSDK_SHIM_DEBUG=1: swallowed static constructor exceptions are printed to stderr.</summary>
    private static readonly bool DebugGuards = Environment.GetEnvironmentVariable("RIMSDK_SHIM_DEBUG") == "1";

    private static readonly string[] GameCodeAssemblies = { "Assembly-CSharp", "Assembly-CSharp-firstpass" };

    public static string GetOrCreate(string managedDir, Action<string>? log = null)
    {
        var gameAsm = Path.Combine(managedDir, "Assembly-CSharp.dll");
        if (!File.Exists(gameAsm))
            throw new FileNotFoundException("Assembly-CSharp.dll not found in " + managedDir);

        string hash;
        using (var sha = SHA256.Create())
        using (var fs = File.OpenRead(gameAsm))
            hash = Convert.ToHexString(sha.ComputeHash(fs))[..16] + "-v" + ShimVersion + (DebugGuards ? "-debug" : "");

        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "RimSdk", "shim", hash);
        var marker = Path.Combine(root, ".complete");
        if (File.Exists(marker))
            return root;

        log?.Invoke($"Creating headless game shim (one-time) in {root}");
        var tmp = root + ".tmp-" + Environment.ProcessId;
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        Directory.CreateDirectory(tmp);
        Rewrite(managedDir, tmp);
        File.WriteAllText(Path.Combine(tmp, ".complete"), DateTime.UtcNow.ToString("o"));
        try
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            Directory.Move(tmp, root);
        }
        catch (IOException) when (File.Exists(marker))
        {
            // Another build created it concurrently.
            Directory.Delete(tmp, true);
        }
        return root;
    }

    private static bool IsFrameworkAssembly(string name) =>
        name == "mscorlib" || name == "netstandard" || name.StartsWith("System", StringComparison.Ordinal) || name.StartsWith("Mono.", StringComparison.Ordinal);

    private static void Rewrite(string managedDir, string outDir)
    {
        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(managedDir);
        foreach (var file in Directory.GetFiles(managedDir, "*.dll"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (IsFrameworkAssembly(name))
                continue;
            AssemblyDefinition asm;
            try
            {
                asm = AssemblyDefinition.ReadAssembly(file, new ReaderParameters { AssemblyResolver = resolver });
            }
            catch (BadImageFormatException)
            {
                continue; // native dll
            }
            using (asm)
            {
                var module = asm.MainModule;
                bool isGameCode = GameCodeAssemblies.Contains(name);
                foreach (var type in module.GetTypes())
                {
                    foreach (var method in type.Methods)
                    {
                        if (method.IsAbstract || IsDelegate(type))
                            continue;
                        bool isNative = method.IsInternalCall || method.IsPInvokeImpl || method.IsRuntime || !method.HasBody || method.RVA == 0;
                        bool forced = StubbedGameMethods.Contains(type.FullName + "::" + method.Name);
                        if (isNative || forced)
                            StubMethod(module, method);
                    }
                    if (isGameCode)
                    {
                        var cctor = type.Methods.FirstOrDefault(m => m.IsConstructor && m.IsStatic && m.HasBody);
                        if (cctor != null)
                            GuardStaticConstructor(module, cctor);
                    }
                }
                asm.Write(Path.Combine(outDir, Path.GetFileName(file)));
            }
        }
    }

    private static bool IsDelegate(TypeDefinition t) =>
        t.BaseType != null && (t.BaseType.FullName == "System.MulticastDelegate" || t.BaseType.FullName == "System.Delegate");

    private static void StubMethod(ModuleDefinition module, MethodDefinition m)
    {
        // Cecil's PInvokeInfo setter turns PInvokeImpl back on, so clear it first.
        if (m.PInvokeInfo != null)
            m.PInvokeInfo = null;
        m.IsPInvokeImpl = false;
        m.IsInternalCall = false;
        m.IsRuntime = false;
        m.IsIL = true;
        m.IsManaged = true;
        m.ImplAttributes &= ~MethodImplAttributes.PreserveSig;
        var body = new MethodBody(m);
        m.Body = body;
        var il = body.GetILProcessor();
        var rt = m.ReturnType;

        var getTypeFromHandle = module.ImportReference(typeof(Type).GetMethod(nameof(Type.GetTypeFromHandle)));
        var getUninitialized = module.ImportReference(typeof(System.Runtime.CompilerServices.RuntimeHelpers).GetMethod(nameof(System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject)));

        if (rt.MetadataType == MetadataType.Void)
        {
            il.Emit(OpCodes.Ret);
            return;
        }
        if (rt.MetadataType == MetadataType.String)
        {
            il.Emit(OpCodes.Ldstr, "");
            il.Emit(OpCodes.Ret);
            return;
        }
        if (rt.IsValueType || rt.IsGenericParameter)
        {
            var v = new VariableDefinition(rt);
            body.Variables.Add(v);
            body.InitLocals = true;
            il.Emit(OpCodes.Ldloca, v);
            il.Emit(OpCodes.Initobj, rt);
            il.Emit(OpCodes.Ldloc, v);
            il.Emit(OpCodes.Ret);
            return;
        }
        if (IsUnityObject(rt))
        {
            // If the method takes a System.Type (e.g. Resources.Load(path, type)), return an
            // instance of that type so callers' casts succeed.
            var typeParam = m.Parameters.FirstOrDefault(p => p.ParameterType.FullName == "System.Type");
            if (typeParam != null)
            {
                var fallback = il.Create(OpCodes.Nop);
                var end = il.Create(OpCodes.Ret);
                il.Emit(OpCodes.Ldarg, typeParam);
                il.Emit(OpCodes.Brfalse, fallback);
                il.Emit(OpCodes.Ldarg, typeParam);
                il.Emit(OpCodes.Callvirt, module.ImportReference(typeof(Type).GetProperty(nameof(Type.IsAbstract))!.GetGetMethod()));
                il.Emit(OpCodes.Brtrue, fallback);
                il.Emit(OpCodes.Ldarg, typeParam);
                il.Emit(OpCodes.Call, getUninitialized);
                il.Emit(OpCodes.Castclass, rt);
                il.Emit(OpCodes.Br, end);
                il.Append(fallback);
                EmitFakeNull(il, rt, getTypeFromHandle, getUninitialized);
                il.Append(end);
                return;
            }
            EmitFakeNull(il, rt, getTypeFromHandle, getUninitialized);
            il.Emit(OpCodes.Ret);
            return;
        }
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ret);
    }

    private static void EmitFakeNull(ILProcessor il, TypeReference rt, MethodReference getTypeFromHandle, MethodReference getUninitialized)
    {
        il.Emit(OpCodes.Ldtoken, rt);
        il.Emit(OpCodes.Call, getTypeFromHandle);
        il.Emit(OpCodes.Call, getUninitialized);
        il.Emit(OpCodes.Castclass, rt);
    }

    private static bool IsUnityObject(TypeReference r)
    {
        try
        {
            if (r.IsArray || r.IsGenericInstance)
                return false;
            var d = r.Resolve();
            if (d == null || d.IsAbstract)
                return false;
            for (var t = d; t != null; t = t.BaseType?.Resolve())
                if (t.FullName == "UnityEngine.Object")
                    return true;
        }
        catch (AssemblyResolutionException)
        {
        }
        return false;
    }

    /// <summary>
    /// Splits a static constructor at every stsfld and wraps each segment in try/catch(Exception).
    /// If branches or existing handlers cross segment boundaries the whole body is wrapped instead.
    /// </summary>
    private static void GuardStaticConstructor(ModuleDefinition module, MethodDefinition m)
    {
        var body = m.Body;
        var ins = body.Instructions;
        var il = body.GetILProcessor();
        var exType = module.ImportReference(typeof(Exception));

        var bounds = new List<int> { 0 };
        for (int i = 0; i < ins.Count - 1; i++)
            if (ins[i].OpCode == OpCodes.Stsfld)
                bounds.Add(i + 1);

        var index = new Dictionary<Instruction, int>();
        for (int i = 0; i < ins.Count; i++) index[ins[i]] = i;
        int SegmentOf(Instruction x)
        {
            int idx = index[x];
            int seg = 0;
            for (int b = 0; b < bounds.Count; b++)
                if (bounds[b] <= idx) seg = b;
            return seg;
        }

        bool splittable = true;
        foreach (var x in ins)
        {
            if (x.Operand is Instruction target && SegmentOf(target) != SegmentOf(x)) { splittable = false; break; }
            if (x.Operand is Instruction[] targets && targets.Any(t => SegmentOf(t) != SegmentOf(x))) { splittable = false; break; }
        }
        foreach (var h in body.ExceptionHandlers)
            if (SegmentOf(h.TryStart) != SegmentOf(h.HandlerEnd ?? ins[^1]))
                splittable = false;
        if (!splittable)
            bounds = new List<int> { 0 };

        var starts = bounds.Select(b => ins[b]).ToList();
        var end = il.Create(OpCodes.Ret);
        foreach (var x in ins.ToList())
        {
            if (x.OpCode == OpCodes.Ret)
            {
                x.OpCode = OpCodes.Leave;
                x.Operand = end;
            }
        }
        for (int si = 0; si < starts.Count; si++)
        {
            var next = si + 1 < starts.Count ? starts[si + 1] : null;
            var tryLeave = il.Create(OpCodes.Leave, next ?? end);
            Instruction pop;
            if (DebugGuards)
            {
                // [shim] <Type>: <exception> on stderr instead of silently dropping it.
                pop = il.Create(OpCodes.Call, module.ImportReference(typeof(Console).GetProperty(nameof(Console.Error))!.GetGetMethod()));
            }
            else
            {
                pop = il.Create(OpCodes.Pop);
            }
            var handlerLeave = il.Create(OpCodes.Leave, next ?? end);
            var handler = new List<Instruction> { pop };
            if (DebugGuards)
            {
                // stack: exception, TextWriter -> TextWriter, string
                var tmp = new VariableDefinition(module.ImportReference(typeof(object)));
                body.Variables.Add(tmp);
                handler.Clear();
                handler.Add(pop = il.Create(OpCodes.Stloc, tmp));
                handler.Add(il.Create(OpCodes.Call, module.ImportReference(typeof(Console).GetProperty(nameof(Console.Error))!.GetGetMethod())));
                handler.Add(il.Create(OpCodes.Ldstr, "[shim] " + m.DeclaringType.FullName + " static field init failed: "));
                handler.Add(il.Create(OpCodes.Ldloc, tmp));
                handler.Add(il.Create(OpCodes.Call, module.ImportReference(typeof(string).GetMethod(nameof(string.Concat), new[] { typeof(object), typeof(object) }))));
                handler.Add(il.Create(OpCodes.Callvirt, module.ImportReference(typeof(System.IO.TextWriter).GetMethod(nameof(System.IO.TextWriter.WriteLine), new[] { typeof(string) }))));
            }
            handler.Add(handlerLeave);
            if (next != null)
            {
                il.InsertBefore(next, tryLeave);
                foreach (var h in handler) il.InsertBefore(next, h);
            }
            else
            {
                il.Append(tryLeave);
                foreach (var h in handler) il.Append(h);
            }
            body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
            {
                TryStart = starts[si],
                TryEnd = pop,
                HandlerStart = pop,
                HandlerEnd = next ?? end,
                CatchType = exType,
            });
        }
        il.Append(end);
    }
}
