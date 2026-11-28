using System;
using System.Collections.Generic;

namespace BaviGeometry.Common
{
    /// <summary>
    /// ONE NODE OF AN FBX FILE (Docs/25, step L1): a name, a list of property values and a list of
    /// child nodes. Binary and ASCII files both read into this one shape.
    ///
    /// | FBX type code | Property value |
    /// |---|---|
    /// | <c>L</c>, <c>I</c>, <c>Y</c> | <see cref="long"/>, <see cref="int"/>, <see cref="short"/> |
    /// | <c>C</c> | <see cref="bool"/> |
    /// | <c>D</c>, <c>F</c> | <see cref="double"/>, <see cref="float"/> |
    /// | <c>S</c> | <see cref="string"/>, decoded as UTF-8 (bytes that are not UTF-8 become U+FFFD) |
    /// | <c>R</c> | <see cref="T:byte[]"/> |
    /// | <c>d</c>, <c>f</c>, <c>l</c>, <c>i</c>, <c>b</c> | <see cref="T:double[]"/>, <see cref="T:float[]"/>, <see cref="T:long[]"/>, <see cref="T:int[]"/>, <see cref="T:bool[]"/> |
    ///
    /// ASCII FILES DO NOT SAY THE TYPE. A whole number reads as <see cref="int"/> (or
    /// <see cref="long"/> when it does not fit), a number with a point or an exponent as
    /// <see cref="double"/>, a bare word (<c>Shading: Y</c>) as <see cref="string"/>, and an array
    /// as <see cref="T:double[]"/> when any of its values has a point, else <see cref="T:int[]"/> or
    /// <see cref="T:long[]"/>. So a <c>Vertices</c> array whose values happen to be whole numbers
    /// reads as <see cref="T:int[]"/>. That is why callers read values through the typed getters
    /// below (<see cref="GetDouble"/>, <see cref="GetDoubles"/>, ...): they accept every number
    /// type that holds the value exactly, in either file form.
    ///
    /// The getters throw <see cref="FbxFormatException"/> when the property is missing or holds
    /// something else: a file that breaks the format is reported, never guessed around.
    ///
    /// COMPRESSED ARRAYS ARE DECODED ON FIRST USE. A binary file's zlib arrays stay compressed
    /// until their property is read (through <see cref="Properties"/> or a getter); most of them
    /// are never needed (<see cref="FbxReader"/>). Reading such a property can therefore throw
    /// <see cref="FbxFormatException"/> when its data is damaged. Decoding is safe from several
    /// threads; two threads reading the same property at once may both decode it.
    /// </summary>
    public sealed class FbxNode
    {
        static readonly object[] NoProperties = new object[0];
        static readonly FbxNode[] NoChildren = new FbxNode[0];

        readonly object[] _values;
        PropertyList _properties;

        public string Name { get; }
        /// <summary>The property values in file order. A compressed array is decoded when its entry is read.</summary>
        public IReadOnlyList<object> Properties => _properties ?? (_properties = new PropertyList(this));
        public IReadOnlyList<FbxNode> Children { get; }

        public FbxNode(string name, IReadOnlyList<object> properties = null, IReadOnlyList<FbxNode> children = null)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            if (properties == null) _values = NoProperties;
            else if (properties is object[] array && array.GetType() == typeof(object[])) _values = array;
            else
            {
                _values = new object[properties.Count];
                for (int i = 0; i < _values.Length; i++) _values[i] = properties[i];
            }
            Children = children ?? NoChildren;
        }

        /// <summary>The value at <paramref name="index"/>, decoding a compressed array the first time.</summary>
        object Value(int index)
        {
            object v = _values[index];
            if (v is FbxDeferredArray deferred)
            {
                v = deferred.Decode();
                _values[index] = v;
            }
            return v;
        }

        sealed class PropertyList : IReadOnlyList<object>
        {
            readonly FbxNode _node;
            public PropertyList(FbxNode node) { _node = node; }
            public int Count => _node._values.Length;
            public object this[int index] => _node.Value(index);

            public IEnumerator<object> GetEnumerator()
            {
                for (int i = 0; i < _node._values.Length; i++) yield return _node.Value(i);
            }

            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }

        /// <summary>The first child with this name, or null.</summary>
        public FbxNode Child(string name)
        {
            var children = Children;
            for (int i = 0; i < children.Count; i++)
                if (children[i].Name == name) return children[i];
            return null;
        }

        /// <summary>Every child with this name, in file order.</summary>
        public IEnumerable<FbxNode> ChildrenNamed(string name)
        {
            var children = Children;
            for (int i = 0; i < children.Count; i++)
                if (children[i].Name == name) yield return children[i];
        }

        object Property(int index, string want)
        {
            if ((uint)index >= (uint)_values.Length)
                throw new FbxFormatException($"'{Name}' has {_values.Length} properties; {want} was expected at position {index}.");
            return Value(index);
        }

        FbxFormatException Wrong(int index, string want, object value) =>
            new FbxFormatException($"'{Name}' property {index} is {Describe(value)}; {want} was expected.");

        static string Describe(object value) => value == null ? "empty" : value.GetType().Name;

        /// <summary>A whole number property: <c>L</c>, <c>I</c>, <c>Y</c>, or a <c>C</c> bool as 0 or 1.</summary>
        public long GetLong(int index)
        {
            object v = Property(index, "a whole number");
            switch (v)
            {
                case long l: return l;
                case int i: return i;
                case short s: return s;
                case bool b: return b ? 1 : 0;
                default: throw Wrong(index, "a whole number", v);
            }
        }

        /// <summary>A whole number property that fits an <see cref="int"/>.</summary>
        public int GetInt(int index)
        {
            long v = GetLong(index);
            if (v < int.MinValue || v > int.MaxValue)
                throw new FbxFormatException($"'{Name}' property {index} is {v}, which does not fit a 32-bit number.");
            return (int)v;
        }

        /// <summary>A number property of any type (ASCII files write 100.0 as 100).</summary>
        public double GetDouble(int index)
        {
            object v = Property(index, "a number");
            switch (v)
            {
                case double d: return d;
                case float f: return f;
                case long l: return l;
                case int i: return i;
                case short s: return s;
                default: throw Wrong(index, "a number", v);
            }
        }

        /// <summary>A string property (<c>S</c>; in ASCII files also a bare word such as <c>Y</c>).</summary>
        public string GetString(int index)
        {
            object v = Property(index, "a string");
            return v as string ?? throw Wrong(index, "a string", v);
        }

        /// <summary>
        /// A number array as doubles: <c>d</c> as it is, <c>f</c>, <c>i</c> and <c>l</c> converted.
        /// The array is shared when it already is a <see cref="T:double[]"/>; do not change it.
        /// </summary>
        public double[] GetDoubles(int index)
        {
            object v = Property(index, "a number array");
            switch (v)
            {
                case double[] d: return d;
                case float[] f:
                {
                    var r = new double[f.Length];
                    for (int i = 0; i < f.Length; i++) r[i] = f[i];
                    return r;
                }
                case int[] n:
                {
                    var r = new double[n.Length];
                    for (int i = 0; i < n.Length; i++) r[i] = n[i];
                    return r;
                }
                case long[] l:
                {
                    var r = new double[l.Length];
                    for (int i = 0; i < l.Length; i++) r[i] = l[i];
                    return r;
                }
                default: throw Wrong(index, "a number array", v);
            }
        }

        /// <summary>
        /// A whole number array as ints: <c>i</c> as it is; <c>l</c>, and <c>d</c> or <c>f</c> whose
        /// values are all whole, converted when every value fits. The array is shared when it
        /// already is an <see cref="T:int[]"/>; do not change it.
        /// </summary>
        public int[] GetInts(int index)
        {
            object v = Property(index, "a whole number array");
            switch (v)
            {
                case int[] n: return n;
                case long[] l:
                {
                    var r = new int[l.Length];
                    for (int i = 0; i < l.Length; i++)
                    {
                        if (l[i] < int.MinValue || l[i] > int.MaxValue)
                            throw new FbxFormatException($"'{Name}' value {i} is {l[i]}, which does not fit a 32-bit number.");
                        r[i] = (int)l[i];
                    }
                    return r;
                }
                case double[] d:
                {
                    var r = new int[d.Length];
                    for (int i = 0; i < d.Length; i++)
                    {
                        double x = d[i];
                        if (!(x >= int.MinValue && x <= int.MaxValue) || x != Math.Floor(x))
                            throw new FbxFormatException($"'{Name}' value {i} is {x}, not a whole number.");
                        r[i] = (int)x;
                    }
                    return r;
                }
                case float[] f:
                {
                    var r = new int[f.Length];
                    for (int i = 0; i < f.Length; i++)
                    {
                        double x = f[i];
                        if (!(x >= int.MinValue && x <= int.MaxValue) || x != Math.Floor(x))
                            throw new FbxFormatException($"'{Name}' value {i} is {x}, not a whole number.");
                        r[i] = (int)x;
                    }
                    return r;
                }
                default: throw Wrong(index, "a whole number array", v);
            }
        }

        public override string ToString() => $"{Name}: {_values.Length} properties, {Children.Count} children";
    }
}
