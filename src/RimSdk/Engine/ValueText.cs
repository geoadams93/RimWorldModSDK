using System;
using System.Globalization;
using System.Reflection;
using RimWorld;
using RimWorld.Planet;
using RimWorld.QuestGen;
using UnityEngine;
using Verse;

namespace RimSdk.Engine
{
    /// <summary>
    /// Formats scalar values exactly the way <see cref="ParseHelper"/> parses them back, and checks the
    /// round trip with the game's own parser.
    /// </summary>
    internal static class ValueText
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>True for types written as element text (as opposed to child elements).</summary>
        public static bool IsScalar(Type t)
        {
            t = Nullable.GetUnderlyingType(t) ?? t;
            // Flags enums are written like vanilla does: "Child, Adult".
            if (t == typeof(string) || typeof(Type).IsAssignableFrom(t) || t.IsEnum)
                return true;
            if (t.IsPrimitive)
                return t != typeof(char) && t != typeof(IntPtr) && t != typeof(UIntPtr);
            return ParseHelper.HandlesType(t);
        }

        /// <summary>Formats <paramref name="value"/>; returns an error message instead when it can't be represented.</summary>
        public static string TryFormat(object value, Type declared, out string error)
        {
            error = null;
            var t = Nullable.GetUnderlyingType(declared) ?? declared;
            if (value == null)
            {
                error = "null";
                return null;
            }
            if (value is Type)
                t = typeof(Type);
            else if (!t.IsInstanceOfType(value))
                t = value.GetType();
            string text = Format(value, t, out error);
            if (text == null)
                return null;

            // Verify with the game's parser (skip strings/types: compared below or by name).
            if (t == typeof(string) || t == typeof(TaggedString))
                return text;
            if (t == typeof(Type))
                return text;
            try
            {
                var back = ParseHelper.FromString(text, t);
                if (!ScalarEquals(back, value))
                {
                    error = $"value '{value}' does not survive the game's parser (parsed back as '{back}')";
                    return null;
                }
            }
            catch (Exception ex)
            {
                error = $"the game cannot parse '{text}' as {t.Name}: {ex.GetBaseException().Message}";
                return null;
            }
            return text;
        }

        private static bool ScalarEquals(object a, object b)
        {
            if (Equals(a, b))
                return true;
            if (a is float fa && b is float fb)
                return float.IsNaN(fa) && float.IsNaN(fb);
            if (a is Color ca && b is Color cb)
                return Mathf.Approximately(ca.r, cb.r) && Mathf.Approximately(ca.g, cb.g) && Mathf.Approximately(ca.b, cb.b) && Mathf.Approximately(ca.a, cb.a);
            if (a is ISlateRef sa && b is ISlateRef sb)
                return sa.SlateRef == sb.SlateRef;
            return false;
        }

        private static string F(float f) => f.ToString("R", Inv);
        private static string D(double d) => d.ToString("R", Inv);

        private static string Format(object v, Type t, out string error)
        {
            error = null;
            switch (v)
            {
                case string s: return EscapeString(s);
                case TaggedString ts: return EscapeString(ts.RawText);
                case bool b: return b ? "true" : "false";
                case float f: return F(f);
                case double d: return D(d);
                case Type type: return XmlTypeInfo.XmlTypeName(type);
                case IntRange r: return r.min == r.max ? r.min.ToString(Inv) : r.min.ToString(Inv) + "~" + r.max.ToString(Inv);
                case FloatRange r: return F(r.min) + "~" + F(r.max);
                case IntVec2 iv2: return "(" + iv2.x.ToString(Inv) + ", " + iv2.z.ToString(Inv) + ")";
                case IntVec3 iv3: return "(" + iv3.x.ToString(Inv) + ", " + iv3.y.ToString(Inv) + ", " + iv3.z.ToString(Inv) + ")";
                case Vector2 v2: return "(" + F(v2.x) + ", " + F(v2.y) + ")";
                case Vector3 v3: return "(" + F(v3.x) + ", " + F(v3.y) + ", " + F(v3.z) + ")";
                case Vector4 v4: return "(" + F(v4.x) + ", " + F(v4.y) + ", " + F(v4.z) + ", " + F(v4.w) + ")";
                case Quaternion q: return "(" + F(q.x) + ", " + F(q.y) + ", " + F(q.z) + ", " + F(q.w) + ")";
                case Rect rect: return "(" + F(rect.x) + ", " + F(rect.y) + ", " + F(rect.width) + ", " + F(rect.height) + ")";
                case Color c:
                    if (c.r > 1f || c.g > 1f || c.b > 1f)
                    {
                        error = $"color {c} has components above 1, which the game's parser reads as 0-255 bytes";
                        return null;
                    }
                    return "(" + F(c.r) + ", " + F(c.g) + ", " + F(c.b) + ", " + F(c.a) + ")";
                case ColorInt ci: return "(" + ci.r.ToString(Inv) + ", " + ci.g.ToString(Inv) + ", " + ci.b.ToString(Inv) + ", " + ci.a.ToString(Inv) + ")";
                case Rot4 rot: return rot.AsInt.ToString(Inv);
                case CellRect cr: return "(" + cr.minX.ToString(Inv) + ", " + cr.minZ.ToString(Inv) + ", " + cr.maxX.ToString(Inv) + ", " + cr.maxZ.ToString(Inv) + ")";
                case CurvePoint cp: return "(" + F(cp.x) + ", " + F(cp.y) + ")";
                case QualityRange qr: return qr.min + "~" + qr.max;
                case ISlateRef sr: return sr.SlateRef ?? "";
            }
            if (t.IsEnum)
            {
                if (XmlTypeInfo.IsFlagsEnum(t))
                    return v.ToString(); // "A, B"; undefined bits come out numeric, which Enum.Parse accepts
                var name = Enum.GetName(t, v);
                return name ?? Convert.ToInt64(v, Inv).ToString(Inv);
            }
            if (v is IFormattable fmt && t.IsPrimitive)
                return fmt.ToString(null, Inv);
            // Remaining ParseHelper types (PlanetTile, NameTriple, ...): rely on their ToString and verify.
            if (ParseHelper.HandlesType(t))
            {
                var s = v.ToString();
                return s;
            }
            error = $"type {t.FullName} has no text representation";
            return null;
        }

        /// <summary>Real newlines are written as the "\n" escape the game understands.</summary>
        public static string EscapeString(string s) => s.Replace("\r\n", "\n").Replace("\n", "\\n");
    }
}
