using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace RimSdk.Engine
{
    /// <summary>
    /// Identity comparison. Required for defs: <c>Def.Equals</c>/<c>GetHashCode</c> compare <c>defNameHash</c>,
    /// which is 0 for every def that hasn't been named and resolved yet, so they would all collide.
    /// </summary>
    internal sealed class ReferenceComparer<T> : IEqualityComparer<T> where T : class
    {
        public static readonly ReferenceComparer<T> Instance = new ReferenceComparer<T>();
        public bool Equals(T x, T y) => ReferenceEquals(x, y);
        public int GetHashCode(T obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
