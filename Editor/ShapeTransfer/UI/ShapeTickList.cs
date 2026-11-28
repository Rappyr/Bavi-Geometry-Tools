using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// A GROUP'S TICKED SHAPES, READ FROM THE COMPONENT ON EVERY DRAW (2.0.90). A group stores its
    /// shapes as <see cref="TransferGroup.blendShapes"/>: one <see cref="BlendShapeEntry"/> (name,
    /// multiplier) per ticked shape. Until 2.0.90 the inspector kept its own copy of the ticks and
    /// rebuilt the entries from it on the next click, so a Ctrl+Z of a tick came back on that click and
    /// an entry whose shape was not on the current source was dropped. These helpers read and write
    /// the serialized entries themselves, so Undo, a prefab revert and a swapped source are honoured.
    /// </summary>
    internal static class ShapeTickList
    {
        /// <summary>Each entry's name and its array index. A repeated name keeps its first index.</summary>
        public static Dictionary<string, int> IndexByName(SerializedProperty entries)
        {
            var map = new Dictionary<string, int>();
            for (int i = 0; i < entries.arraySize; i++)
            {
                string name = entries.GetArrayElementAtIndex(i).FindPropertyRelative("name").stringValue;
                if (!string.IsNullOrEmpty(name) && !map.ContainsKey(name)) map[name] = i;
            }
            return map;
        }

        /// <summary>The multiplier of the entry at <paramref name="index"/>.</summary>
        public static SerializedProperty Multiplier(SerializedProperty entries, int index) =>
            entries.GetArrayElementAtIndex(index).FindPropertyRelative("multiplier");

        /// <summary>
        /// Tick (add an entry at ×1) or untick (remove its entries) one shape. Other entries, including
        /// shapes the source does not have, are left as they are.
        /// </summary>
        public static void SetTicked(SerializedProperty entries, string name, bool on)
        {
            if (string.IsNullOrEmpty(name)) return;
            if (on)
            {
                if (IndexByName(entries).ContainsKey(name)) return;
                int at = entries.arraySize;
                entries.InsertArrayElementAtIndex(at);
                SerializedProperty entry = entries.GetArrayElementAtIndex(at);
                entry.FindPropertyRelative("name").stringValue = name;
                entry.FindPropertyRelative("multiplier").floatValue = 1f;
                entry.FindPropertyRelative("inverted").boolValue = false;   // a new element copies the one before it
                return;
            }
            for (int i = entries.arraySize - 1; i >= 0; i--)
                if (entries.GetArrayElementAtIndex(i).FindPropertyRelative("name").stringValue == name)
                    entries.DeleteArrayElementAtIndex(i);
        }

        /// <summary>Tick or untick several shapes at once.</summary>
        public static void SetTicked(SerializedProperty entries, IEnumerable<string> names, bool on)
        {
            foreach (string name in names) SetTicked(entries, name, on);
        }

        /// <summary>Whether the entry at <paramref name="index"/> is inverted (Transfer Inverted).</summary>
        public static bool IsInverted(SerializedProperty entries, int index) =>
            index >= 0 && index < entries.arraySize && entries.GetArrayElementAtIndex(index).FindPropertyRelative("inverted").boolValue;

        /// <summary>Transfer Inverted on or off for one shape; on ticks it first (version 9, 2026-11-21).</summary>
        public static void SetInverted(SerializedProperty entries, string name, bool on)
        {
            if (string.IsNullOrEmpty(name)) return;
            if (on) SetTicked(entries, name, true);
            if (!IndexByName(entries).TryGetValue(name, out int index)) return;
            entries.GetArrayElementAtIndex(index).FindPropertyRelative("inverted").boolValue = on;
        }

        /// <summary>Set one ticked shape's multiplier, kept within the field's range (0 to 3).</summary>
        public static void SetMultiplier(SerializedProperty entries, string name, float multiplier)
        {
            if (!IndexByName(entries).TryGetValue(name, out int index)) return;
            Multiplier(entries, index).floatValue = Mathf.Clamp(multiplier, 0f, 3f);
        }
    }
}
