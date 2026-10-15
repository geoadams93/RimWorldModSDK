using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;

namespace RimSdk.Engine
{
    /// <summary>
    /// Minimal IL decoder. Used to infer the XML shape of types with a custom
    /// <c>LoadDataFromXmlCustom</c> loader (which field is the element name, which is the text), and to
    /// find translation keys used by the mod's code.
    /// </summary>
    internal static class IlScanner
    {
        internal struct Instruction
        {
            public OpCode OpCode;
            public int Offset;
            public object Operand; // string (ldstr), MethodBase (call*), FieldInfo (ld/stfld), int token otherwise
        }

        private static readonly Dictionary<short, OpCode> OpCodesByValue = BuildOpCodeTable();

        private static Dictionary<short, OpCode> BuildOpCodeTable()
        {
            var map = new Dictionary<short, OpCode>();
            foreach (var f in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (f.GetValue(null) is OpCode op)
                    map[op.Value] = op;
            }
            return map;
        }

        /// <summary>
        /// Index of the instruction that pushed argument <paramref name="argIndex"/> of the call at
        /// <paramref name="callIndex"/>, found by walking back over stack effects. -1 if it can't be determined
        /// (branches are ignored, which is fine for straight-line argument evaluation).
        /// </summary>
        public static int FindArgumentSource(List<Instruction> il, int callIndex, int argIndex)
        {
            var call = (MethodBase)il[callIndex].Operand;
            int argCount = call.GetParameters().Length + (call.IsStatic ? 0 : 1);
            int remaining = argCount - argIndex; // stack slots from the top down to (and including) our argument
            for (int j = callIndex - 1; j >= 0; j--)
            {
                int push = Pushes(il[j]);
                int pop = Pops(il[j]);
                if (push < 0 || pop < 0)
                    return -1;
                if (remaining <= push)
                    return j;
                remaining = remaining - push + pop;
            }
            return -1;
        }

        private static int Pushes(Instruction ins)
        {
            switch (ins.OpCode.StackBehaviourPush)
            {
                case StackBehaviour.Push0: return 0;
                case StackBehaviour.Push1_push1: return 2;
                case StackBehaviour.Varpush:
                    if (ins.Operand is MethodInfo mi) return mi.ReturnType == typeof(void) ? 0 : 1;
                    return ins.Operand is ConstructorInfo ? 0 : -1;
                default: return 1;
            }
        }

        private static int Pops(Instruction ins)
        {
            switch (ins.OpCode.StackBehaviourPop)
            {
                case StackBehaviour.Pop0: return 0;
                case StackBehaviour.Pop1:
                case StackBehaviour.Popi:
                case StackBehaviour.Popref: return 1;
                case StackBehaviour.Pop1_pop1:
                case StackBehaviour.Popi_pop1:
                case StackBehaviour.Popi_popi:
                case StackBehaviour.Popi_popi8:
                case StackBehaviour.Popi_popr4:
                case StackBehaviour.Popi_popr8:
                case StackBehaviour.Popref_pop1:
                case StackBehaviour.Popref_popi: return 2;
                case StackBehaviour.Popi_popi_popi:
                case StackBehaviour.Popref_popi_popi:
                case StackBehaviour.Popref_popi_popi8:
                case StackBehaviour.Popref_popi_popr4:
                case StackBehaviour.Popref_popi_popr8:
                case StackBehaviour.Popref_popi_popref:
                case StackBehaviour.Popref_popi_pop1: return 3;
                case StackBehaviour.Varpop:
                    if (ins.Operand is MethodBase mb)
                    {
                        int n = mb.GetParameters().Length;
                        if (!mb.IsStatic && !(mb is ConstructorInfo && ins.OpCode.Value == OpCodes.Newobj.Value)) n++;
                        return n;
                    }
                    return ins.OpCode.Value == OpCodes.Ret.Value ? 0 : -1;
                default: return -1;
            }
        }

        public static List<Instruction> Decode(MethodBase method)
        {
            var result = new List<Instruction>();
            var body = method.GetMethodBody();
            if (body == null)
                return result;
            var il = body.GetILAsByteArray();
            var module = method.Module;
            Type[] typeArgs = method.DeclaringType != null && method.DeclaringType.IsGenericType ? method.DeclaringType.GetGenericArguments() : null;
            Type[] methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;
            int pos = 0;
            while (pos < il.Length)
            {
                int start = pos;
                short value = il[pos++];
                if (value == 0xFE)
                    value = (short)(0xFE00 | il[pos++]);
                if (!OpCodesByValue.TryGetValue(value, out var op))
                    break;
                object operand = null;
                switch (op.OperandType)
                {
                    case OperandType.InlineNone:
                        break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.ShortInlineI:
                    case OperandType.ShortInlineVar:
                        operand = il[pos];
                        pos += 1;
                        break;
                    case OperandType.InlineVar:
                        pos += 2;
                        break;
                    case OperandType.InlineI8:
                    case OperandType.InlineR:
                        pos += 8;
                        break;
                    case OperandType.ShortInlineR:
                        pos += 4;
                        break;
                    case OperandType.InlineSwitch:
                        int count = BitConverter.ToInt32(il, pos);
                        pos += 4 + count * 4;
                        break;
                    case OperandType.InlineString:
                    {
                        int token = BitConverter.ToInt32(il, pos);
                        pos += 4;
                        try { operand = module.ResolveString(token); } catch (ArgumentException) { }
                        break;
                    }
                    case OperandType.InlineMethod:
                    {
                        int token = BitConverter.ToInt32(il, pos);
                        pos += 4;
                        try { operand = module.ResolveMethod(token, typeArgs, methodArgs); } catch (Exception) { }
                        break;
                    }
                    case OperandType.InlineField:
                    {
                        int token = BitConverter.ToInt32(il, pos);
                        pos += 4;
                        try { operand = module.ResolveField(token, typeArgs, methodArgs); } catch (Exception) { }
                        break;
                    }
                    default:
                        operand = BitConverter.ToInt32(il, pos);
                        pos += 4;
                        break;
                }
                result.Add(new Instruction { OpCode = op, Offset = start, Operand = operand });
            }
            return result;
        }
    }
}
