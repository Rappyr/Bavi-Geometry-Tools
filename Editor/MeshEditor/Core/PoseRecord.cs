using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// THE POSE BEFORE THE POSE ITEMS (Symmetry ▸ Pose, 2.0.84), so Restore Pose and leaving edit mode
    /// can put every bone back exactly.
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | Recorded before the first change: each bone's local position, rotation and scale, as bits | Restore writes the same bits back; a later item adds only bones not yet recorded, so the record is always the pose from before the first item |
    /// | Kept in SessionState as JSON (instance ids and values) | A script reload keeps it; a record found after a reload with no session running is put back (the pose items are an editing helper) |
    /// | Not in Unity's Undo | A Ctrl+Z the Mesh Editor's own history does not take falls through to Unity's Undo (the Scene view and the window use the event only when their history has a step); with the bones in Unity's Undo, that Ctrl+Z would turn the pose back behind the Mesh Editor, and Ctrl+Z in the Hierarchy would too. Restore Pose is the undo |
    /// | A prefab instance's overrides: the list before the first change is kept | Measured on 2022.3: a bone moved by script, and the restore's own writes (see <see cref="Write"/>), record no override, so a pose and its restore leave the list as it was. An override recorded on a recorded bone after the first change (the user turning it with the rotate tool) is taken out again, or gets its old value back, so the list is the one from before; the session then puts its working meshes back on (setting overrides applies the instance from its prefab again) |
    /// | A scene or prefab saved while posed is saved with the recorded pose | The bones go back for the save and are posed again after it; a save that fails is posed again on the next editor tick |
    /// | A bone changed by hand after an item (the rotate tool, the Inspector) is put back too, and the restore's line names it; afterwards, when Unity's Undo or Redo performs a step recorded while posed, the bones put back get their own pose again | The bits each item wrote are kept, so a hand change is told apart from the item's own. Unity's Undo holds the helper pose as the "before" of that hand change, and Undo.ClearUndo does not take such a step out (it takes only RegisterCompleteObjectUndo steps): a later Ctrl+Z, outside edit mode or with nothing left in the Mesh Editor's history, would put the helper pose back with no record left to restore it |
    /// | A bone given another parent after an item is left where it is, and the line says so | Its recorded local values belong to its old parent; under the new one they would put it somewhere else |
    /// | While the Animation window previews, nothing is put back: leaving edit mode keeps the record, and the bones go back when the preview stops | A write during a preview does not stay: when the preview stops, Unity puts back the values it found when it started, which are the helper pose |
    /// | Play Mode starting puts the pose back first | Unity keeps the scene as it is when Play Mode starts and brings it back afterwards; the pose must be the user's own by then |
    /// </summary>
    [InitializeOnLoad]
    internal static class PoseRecord
    {
        internal const string SessionKey = "BaviGeometry.MeshEditor.PoseRecord";

        [Serializable]
        internal sealed class Entry
        {
            public int Id;
            public string Name;
            /// <summary>Local position (3), rotation (4), scale (3), as float bits so a restore is exact.</summary>
            public int[] Bits = new int[10];
            /// <summary>The parent when recorded (its instance id, 0 for none).</summary>
            public int Parent;
            /// <summary>The bits the last item that moved the bone wrote (the recorded bits until one does).</summary>
            public int[] Posed;
        }

        [Serializable]
        internal sealed class Modification
        {
            public int Target;
            public string Path;
            public string Value;
            public int Reference;
        }

        [Serializable]
        internal sealed class Instance
        {
            public int Root;
            public List<Modification> Before = new List<Modification>();
        }

        [Serializable]
        internal sealed class Data
        {
            public List<Entry> Entries = new List<Entry>();
            public List<Instance> Instances = new List<Instance>();
            /// <summary>Unity's undo group when the record started: every group after it, up to the restore, was recorded while posed.</summary>
            public int UndoGroup;
        }

        /// <summary>What a restore did.</summary>
        internal readonly struct Result
        {
            public readonly int Restored, Missing, OverridesRemoved, OverridesPutBack;
            /// <summary>Bones changed by hand after the items (put back too), and bones given another parent (left alone).</summary>
            public readonly IReadOnlyList<string> ChangedByHand, Reparented;
            public Result(int restored, int missing, int removed, int putBack, IReadOnlyList<string> byHand = null, IReadOnlyList<string> reparented = null)
            {
                Restored = restored; Missing = missing; OverridesRemoved = removed; OverridesPutBack = putBack;
                ChangedByHand = byHand ?? Array.Empty<string>();
                Reparented = reparented ?? Array.Empty<string>();
            }

            /// <summary>True when the restore changed or found anything worth a line.</summary>
            public bool AnythingToSay => Restored + Missing + OverridesRemoved + OverridesPutBack + ChangedByHand.Count + Reparented.Count > 0;

            /// <summary>"3 bones; 1 bone recorded no longer exists; …", for the Console lines.</summary>
            public string Details()
            {
                string Bones(int n) => n == 1 ? "1 bone" : n + " bones";
                string Names(IReadOnlyList<string> names) => names.Count <= 4 ? string.Join(", ", names) : string.Join(", ", names.Take(4)) + $" and {names.Count - 4} more";
                var s = new System.Text.StringBuilder(Bones(Restored));
                if (Missing > 0) s.Append($"; {Bones(Missing)} recorded no longer {(Missing == 1 ? "exists" : "exist")}");
                if (OverridesRemoved > 0)
                    s.Append($"; took out {OverridesRemoved} prefab {(OverridesRemoved == 1 ? "override" : "overrides")} recorded on these bones after the first Symmetry ▸ Pose change");
                if (OverridesPutBack > 0)
                    s.Append($"; {OverridesPutBack} prefab {(OverridesPutBack == 1 ? "override" : "overrides")} got {(OverridesPutBack == 1 ? "its" : "their")} value from before the first Symmetry ▸ Pose change back");
                if (ChangedByHand.Count > 0)
                    s.Append($"; {Names(ChangedByHand)} had been turned, moved or scaled by hand after Symmetry ▸ Pose, and {(ChangedByHand.Count == 1 ? "that change was" : "those changes were")} "
                           + $"undone too (a Ctrl+Z that would bring the helper pose back on {(ChangedByHand.Count == 1 ? "it" : "them")} puts {(ChangedByHand.Count == 1 ? "its" : "their")} own pose back instead)");
                if (Reparented.Count > 0)
                    s.Append($"; {Names(Reparented)} {(Reparented.Count == 1 ? "was" : "were")} given another parent after Symmetry ▸ Pose, so {(Reparented.Count == 1 ? "it was" : "they were")} left where {(Reparented.Count == 1 ? "it is" : "they are")}");
                return s.ToString();
            }
        }

        static Data _data;
        static readonly HashSet<int> _ids = new HashSet<int>();

        static PoseRecord()
        {
            // A record that outlived its session (a reload, with edit mode gone): the pose goes back.
            EditorApplication.delayCall += RestoreLeftover;
            // Bones watched after a restore (Unity's Undo history outlives a script reload).
            if (!string.IsNullOrEmpty(SessionState.GetString(WatchKey, null))) HookUndo();
            EditorApplication.playModeStateChanged -= PlayModeTick;
            EditorApplication.playModeStateChanged += PlayModeTick;
        }

        static Data Current
        {
            get
            {
                if (_data != null) return _data;
                _data = new Data();
                string json = SessionState.GetString(SessionKey, null);
                if (!string.IsNullOrEmpty(json))
                {
                    try { _data = JsonUtility.FromJson<Data>(json) ?? new Data(); }
                    catch { _data = new Data(); }
                    _data.Entries ??= new List<Entry>();
                    _data.Instances ??= new List<Instance>();
                }
                _ids.Clear();
                foreach (Entry e in _data.Entries) _ids.Add(e.Id);
                if (_data.Entries.Count > 0) HookSaveGuard();
                return _data;
            }
        }

        /// <summary>True while a Pose item has moved bones that Restore Pose can put back.</summary>
        internal static bool HasRecord => Current.Entries.Count > 0;

        /// <summary>How many bones are recorded.</summary>
        internal static int Count => Current.Entries.Count;

        internal static bool Contains(Transform bone)
        {
            if (bone == null) return false;
            _ = Current;
            return _ids.Contains(bone.GetInstanceID());
        }

        /// <summary>
        /// Record the bones not yet recorded, before they change. A bone of a prefab instance also
        /// records its outermost instance's overrides, once per instance.
        /// </summary>
        /// <returns>How many bones were added.</returns>
        internal static int Add(IEnumerable<Transform> bones)
        {
            Data data = Current;
            int added = 0;
            foreach (Transform bone in bones)
            {
                if (bone == null || !_ids.Add(bone.GetInstanceID())) continue;
                if (data.Entries.Count == 0)
                {
                    // The record starts: what Unity's Undo records from here on is recorded while posed.
                    data.UndoGroup = Undo.GetCurrentGroup();
                    Undo.IncrementCurrentGroup();
                }
                RecordInstance(data, bone);
                var entry = new Entry { Id = bone.GetInstanceID(), Name = bone.name, Parent = bone.parent != null ? bone.parent.GetInstanceID() : 0 };
                Read(bone, entry.Bits);
                entry.Posed = (int[])entry.Bits.Clone();
                data.Entries.Add(entry);
                added++;
            }
            if (added > 0) { Save(); HookSaveGuard(); }
            return added;
        }

        /// <summary>After an item: the bits it wrote to the bones it moved, so a later change by hand can be told apart.</summary>
        internal static void NoteMoved(IEnumerable<Transform> moved)
        {
            Data data = Current;
            if (data.Entries.Count == 0) return;
            Dictionary<int, Entry> byId = data.Entries.ToDictionary(e => e.Id);
            bool any = false;
            foreach (Transform bone in moved)
            {
                if (bone == null || !byId.TryGetValue(bone.GetInstanceID(), out Entry entry)) continue;
                entry.Posed ??= new int[10];
                Read(bone, entry.Posed);
                any = true;
            }
            if (any) Save();
        }

        static int[] PosedOf(Entry entry) => entry.Posed != null && entry.Posed.Length == 10 ? entry.Posed : entry.Bits;

        /// <summary>Put every recorded bone back exactly, undo the overrides the pose added, and forget the record.</summary>
        internal static Result Restore()
        {
            Data data = Current;
            int restored = 0, missing = 0;
            var alive = new List<(Transform bone, Entry entry)>();
            var byHand = new List<string>();
            var reparented = new List<string>();
            SwapInAll();   // a save that never finished: its bones are posed again before they go back
            var now = new int[10];
            foreach (Entry entry in data.Entries)
            {
                if (!(EditorUtility.InstanceIDToObject(entry.Id) is Transform bone) || bone == null) { missing++; continue; }
                int parent = bone.parent != null ? bone.parent.GetInstanceID() : 0;
                if (entry.Parent != 0 && parent != entry.Parent) { reparented.Add(bone.name); continue; }
                alive.Add((bone, entry));
                Read(bone, now);
                bool sincePosed = !SameBits(now, PosedOf(entry));
                if (SameBits(now, entry.Bits)) continue;   // a source bone a mirror read but did not move
                if (sincePosed) byHand.Add(bone.name);
                Write(bone, entry.Bits);
                restored++;
            }
            int removed = 0, putBack = 0;
            foreach (Instance instance in data.Instances) RestoreOverrides(instance, alive, ref removed, ref putBack);
            // Setting overrides applies their values from text; the recorded bits are the last word.
            foreach ((Transform bone, Entry entry) in alive)
            {
                Read(bone, now);
                if (!SameBits(now, entry.Bits)) Write(bone, entry.Bits);
            }
            int startedIn = data.UndoGroup, restoredIn = Undo.GetCurrentGroup();
            Undo.IncrementCurrentGroup();   // what Unity's Undo records from here on is the user's own again
            Clear();
            WatchAfterRestore(alive, startedIn, restoredIn);
            return new Result(restored, missing, removed, putBack, byHand, reparented);
        }

        // ── After a restore: Unity's Undo and the helper pose ──
        //
        // A change made by hand to a moved bone while posed (the rotate tool, the Inspector) is a Unity Undo step
        // whose "before" is the helper pose. The restore writes outside Unity's Undo, and Undo.ClearUndo takes out
        // only steps recorded with Undo.RegisterCompleteObjectUndo (Unity's own words; measured on 2022.3 for a
        // rotate-tool step), so a later Ctrl+Z (outside edit mode, or with nothing left in the Mesh Editor's
        // history) would put the helper pose back on that bone, part of it even (Unity undoes each number that
        // changed, so a turn comes back mixed with the restored one), with no record left. So the restore watches
        // the bones it put back, for the undo groups recorded while posed: when Unity's Undo or Redo performs one
        // of those groups, each watched bone that left its own pose gets it back, and one Console line says so.
        // Groups from before the first item, and from after the restore, are the user's own and are never touched.

        [Serializable]
        internal sealed class Watch
        {
            public int Id;
            public string Name;
            /// <summary>The bone's own pose (the recorded bits).</summary>
            public int[] Own;
            /// <summary>The undo groups recorded while posed: after <see cref="From"/>, up to and with <see cref="To"/>.</summary>
            public int From, To;
        }

        [Serializable]
        sealed class WatchData
        {
            public List<Watch> Items = new List<Watch>();
        }

        const string WatchKey = SessionKey + ".AfterRestore";
        const int MostWatched = 4096;
        static WatchData _watch;
        static bool _undoHooked;

        static WatchData Watched
        {
            get
            {
                if (_watch != null) return _watch;
                _watch = new WatchData();
                string json = SessionState.GetString(WatchKey, null);
                if (!string.IsNullOrEmpty(json))
                {
                    try { _watch = JsonUtility.FromJson<WatchData>(json) ?? new WatchData(); }
                    catch { _watch = new WatchData(); }
                    _watch.Items ??= new List<Watch>();
                }
                return _watch;
            }
        }

        /// <summary>How many bones are watched after the restores (the tests).</summary>
        internal static int WatchedCount => Watched.Items.Count;

        /// <summary>Stop watching every bone (the tests).</summary>
        internal static void ForgetWatches()
        {
            _watch = new WatchData();
            SessionState.EraseString(WatchKey);
        }

        static void WatchAfterRestore(List<(Transform bone, Entry entry)> alive, int from, int to)
        {
            // No undo group recorded while posed; or a record from before the start was kept (read back with 0).
            if (from <= 0 || to <= from || alive.Count == 0) return;
            WatchData data = Watched;
            foreach ((Transform bone, Entry entry) in alive)
                data.Items.Add(new Watch { Id = entry.Id, Name = bone.name, Own = (int[])entry.Bits.Clone(), From = from, To = to });
            if (data.Items.Count > MostWatched) data.Items.RemoveRange(0, data.Items.Count - MostWatched);
            SessionState.SetString(WatchKey, JsonUtility.ToJson(data));
            HookUndo();
        }

        static void HookUndo()
        {
            if (_undoHooked) return;
            _undoHooked = true;
            Undo.undoRedoEvent += OnUndoRedo;
        }

        static void OnUndoRedo(in UndoRedoInfo info) => AfterUnityUndo(info.undoGroup);

        /// <summary>
        /// After Unity's Undo or Redo performed <paramref name="group"/>: when it was recorded while posed, each bone
        /// watched for it that is not recorded again and has left its own pose gets it back. Returns the Console line, or null.
        /// </summary>
        internal static string AfterUnityUndo(int group)
        {
            WatchData data = Watched;
            if (data.Items.Count == 0) return null;
            _ = Current;
            var corrected = new List<string>();
            var done = new HashSet<int>();
            var now = new int[10];
            for (int i = data.Items.Count - 1; i >= 0; i--)   // the latest restore first
            {
                Watch w = data.Items[i];
                if (group <= w.From || group > w.To || w.Own == null || w.Own.Length != 10) continue;
                if (_ids.Contains(w.Id) || !done.Add(w.Id)) continue;   // recorded again: the record has it
                if (!(EditorUtility.InstanceIDToObject(w.Id) is Transform bone) || bone == null) continue;
                Read(bone, now);
                if (SameBits(now, w.Own)) continue;
                Write(bone, w.Own);
                corrected.Add(bone.name);
            }
            if (corrected.Count == 0) return null;
            bool one = corrected.Count == 1;
            string line = $"[Mesh Editor] Pose: Unity's Undo or Redo brought part of the helper pose back on {string.Join(", ", corrected)} "
                        + $"(a change by hand made while Symmetry ▸ Pose had moved {(one ? "it" : "them")}); {(one ? "it was" : "they were")} put back to {(one ? "its" : "their")} own pose again.";
            Debug.Log(line);
            return line;
        }

        // ── The Animation window's preview, and Play Mode ──

        static bool _waitingForPreview;

        /// <summary>True while a restore waits for the Animation window's preview to stop.</summary>
        internal static bool WaitingForPreview => _waitingForPreview;

        /// <summary>Put the pose back once the Animation window's preview stops (a write during it would not stay).</summary>
        internal static void RestoreWhenPreviewEnds()
        {
            if (_waitingForPreview) return;
            _waitingForPreview = true;
            EditorApplication.update += PreviewTick;
        }

        static void PreviewTick() => PutBackIfPreviewEnded();

        /// <summary>
        /// The editor tick while a restore waits: once the preview has stopped, and no edit session has the
        /// record (its own exit or Restore Pose puts it back), the pose goes back. Returns the Console line, or
        /// null when nothing was done yet.
        /// </summary>
        internal static string PutBackIfPreviewEnded()
        {
            if (AnimationMode.InAnimationMode()) return null;
            _waitingForPreview = false;
            EditorApplication.update -= PreviewTick;
            if (MeshEditorSession.IsActive || !HasRecord) return null;
            Result result = Restore();
            string line = $"[Mesh Editor] Pose: the Animation window's preview stopped, so the pose from before the first Symmetry ▸ Pose change was put back ({result.Details()}).";
            Debug.Log(line);
            return line;
        }

        static void PlayModeTick(PlayModeStateChange change) => OnPlayModeStateChanged(change);

        /// <summary>
        /// Play Mode starting: Unity keeps the scene as it is now and brings it back when Play Mode ends, so the
        /// pose goes back first (the session itself ends later, as scripts reload). Returns the Console line, or null.
        /// </summary>
        internal static string OnPlayModeStateChanged(PlayModeStateChange change)
        {
            if (change != PlayModeStateChange.ExitingEditMode || !HasRecord) return null;
            if (AnimationMode.InAnimationMode()) return null;   // the preview ends with edit mode; the wait puts it back
            try
            {
                Result result = Restore();
                string line = $"[Mesh Editor] Pose: Play Mode is starting, so the pose from before the first Symmetry ▸ Pose change was put back first ({result.Details()}).";
                Debug.Log(line);
                return line;
            }
            catch (Exception e)
            {
                Debug.LogError("[Mesh Editor] Pose: putting back the bones Symmetry ▸ Pose moved failed as Play Mode started.\n" + e);
                return null;
            }
        }

        /// <summary>Drop the copy in memory, as a script reload does: the next read comes from SessionState (the tests).</summary>
        internal static void ForgetInMemory()
        {
            _data = null;
            _ids.Clear();
        }

        /// <summary>Forget the record without touching a bone.</summary>
        internal static void Clear()
        {
            _data = new Data();
            _ids.Clear();
            _swapped.Clear();
            SessionState.EraseString(SessionKey);
            UnhookSaveGuard();
        }

        static void RestoreLeftover()
        {
            if (MeshEditorSession.IsActive || !HasRecord) return;
            if (AnimationMode.InAnimationMode()) { RestoreWhenPreviewEnds(); return; }
            Result result = Restore();
            Debug.Log($"[Mesh Editor] Pose: the bones Symmetry ▸ Pose had moved were still posed after the scripts reloaded; " +
                      $"they were put back ({result.Details()}).");
        }

        static void Save() => SessionState.SetString(SessionKey, JsonUtility.ToJson(_data));

        static void Read(Transform bone, int[] bits)
        {
            Vector3 p = bone.localPosition, s = bone.localScale;
            Quaternion q = bone.localRotation;
            bits[0] = Bits(p.x); bits[1] = Bits(p.y); bits[2] = Bits(p.z);
            bits[3] = Bits(q.x); bits[4] = Bits(q.y); bits[5] = Bits(q.z); bits[6] = Bits(q.w);
            bits[7] = Bits(s.x); bits[8] = Bits(s.y); bits[9] = Bits(s.z);
        }

        /// <summary>
        /// Write the recorded values back, bit for bit. Not through the setters: the rotation setter
        /// normalises the quaternion, and about one write in eleven then comes back a bit off (measured on
        /// 2022.3: 1812 of 2000 random rotations kept their bits; nudging the input a bit reached only 134
        /// of the 464 others). Not through a SerializedObject on a prefab instance's bone either: that is
        /// exact but records prefab overrides (4 per rotation, measured), and taking them out again
        /// re-applies the instance from its prefab, which would also undo the working mesh the session
        /// shows on its renderer. EditorJsonUtility.FromJsonOverwrite with only the three values is exact
        /// (2000 of 2000) and records no override, except that a negative zero reads back as zero ("-0"
        /// too). Then the position and scale setters (exact), and for the rotation: on a scene object a
        /// SerializedObject (exact); on a prefab instance's bone the setter, unless its normalising moves
        /// another bit, and then the JSON write stands, only the sign of that zero off (the same number).
        /// </summary>
        static void Write(Transform bone, int[] bits)
        {
            EditorJsonUtility.FromJsonOverwrite(Json(bits), bone);
            var now = new int[10];
            Read(bone, now);
            if (SameBits(now, bits)) return;
            // A negative zero: the position and scale setters keep it.
            var p = new Vector3(Float(bits[0]), Float(bits[1]), Float(bits[2]));
            var q = new Quaternion(Float(bits[3]), Float(bits[4]), Float(bits[5]), Float(bits[6]));
            var s = new Vector3(Float(bits[7]), Float(bits[8]), Float(bits[9]));
            bone.localPosition = p;
            bone.localScale = s;
            bool rotationOff = false;
            for (int i = 3; i < 7; i++) rotationOff |= now[i] != bits[i];
            if (!rotationOff) return;
            if (!PrefabUtility.IsPartOfPrefabInstance(bone))
            {
                // A SerializedObject writes the bits as given, but only a value that compares as changed, and
                // -0 equals 0: so another value first.
                var so = new SerializedObject(bone);
                SerializedProperty rotation = so.FindProperty("m_LocalRotation");
                rotation.quaternionValue = new Quaternion(1f, 0f, 0f, 0f);
                so.ApplyModifiedPropertiesWithoutUndo();
                so.Update();
                rotation = so.FindProperty("m_LocalRotation");
                rotation.quaternionValue = q;
                so.ApplyModifiedPropertiesWithoutUndo();
                return;
            }
            bone.localRotation = q;
            // The setter normalises; when that moved another component, the JSON write was closer (only the sign of a zero off).
            Read(bone, now);
            for (int i = 3; i < 7; i++)
                if (now[i] != bits[i] && !(Float(now[i]) == 0f && Float(bits[i]) == 0f))
                {
                    EditorJsonUtility.FromJsonOverwrite(Json(bits), bone);
                    bone.localPosition = p;
                    bone.localScale = s;
                    return;
                }
        }

        static string Json(int[] bits)
        {
            string F(int i) => Float(bits[i]).ToString("G9", System.Globalization.CultureInfo.InvariantCulture);
            return "{\"Transform\":{"
                 + $"\"m_LocalPosition\":{{\"x\":{F(0)},\"y\":{F(1)},\"z\":{F(2)}}},"
                 + $"\"m_LocalRotation\":{{\"x\":{F(3)},\"y\":{F(4)},\"z\":{F(5)},\"w\":{F(6)}}},"
                 + $"\"m_LocalScale\":{{\"x\":{F(7)},\"y\":{F(8)},\"z\":{F(9)}}}}}}}";
        }

        static bool SameBits(int[] a, int[] b)
        {
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        static int Bits(float f) => BitConverter.ToInt32(BitConverter.GetBytes(f), 0);
        static float Float(int bits) => BitConverter.ToSingle(BitConverter.GetBytes(bits), 0);

        // ── Prefab instances ──

        static readonly string[] PosePaths = { "m_LocalPosition", "m_LocalRotation", "m_LocalScale", "m_LocalEulerAnglesHint" };

        static bool IsPosePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            foreach (string p in PosePaths) if (path.StartsWith(p, StringComparison.Ordinal)) return true;
            return false;
        }

        static void RecordInstance(Data data, Transform bone)
        {
            if (!PrefabUtility.IsPartOfPrefabInstance(bone)) return;
            GameObject root = PrefabUtility.GetOutermostPrefabInstanceRoot(bone);
            if (root == null) return;
            int id = root.GetInstanceID();
            foreach (Instance known in data.Instances) if (known.Root == id) return;
            var instance = new Instance { Root = id };
            PropertyModification[] modifications = PrefabUtility.GetPropertyModifications(root);
            if (modifications != null)
                foreach (PropertyModification m in modifications)
                    instance.Before.Add(new Modification
                    {
                        Target = m.target != null ? m.target.GetInstanceID() : 0,
                        Path = m.propertyPath,
                        Value = m.value,
                        Reference = m.objectReference != null ? m.objectReference.GetInstanceID() : 0,
                    });
            data.Instances.Add(instance);
        }

        /// <summary>
        /// On one prefab instance: an override on a recorded bone's position, rotation or scale that was
        /// not there before the first change goes; one that was there gets its old value back; one that
        /// was there and went comes back. Every other override is left as it is now.
        /// </summary>
        static void RestoreOverrides(Instance instance, List<(Transform bone, Entry entry)> alive, ref int removed, ref int putBack)
        {
            if (!(EditorUtility.InstanceIDToObject(instance.Root) is GameObject root) || root == null || !PrefabUtility.IsPartOfPrefabInstance(root)) return;
            var sources = new HashSet<int>();
            foreach ((Transform bone, Entry _) in alive)
            {
                if (!PrefabUtility.IsPartOfPrefabInstance(bone) || PrefabUtility.GetOutermostPrefabInstanceRoot(bone) != root) continue;
                Transform source = PrefabUtility.GetCorrespondingObjectFromSource(bone);
                if (source != null) sources.Add(source.GetInstanceID());
            }
            if (sources.Count == 0) return;

            Modification BeforeOf(int target, string path)
            {
                foreach (Modification b in instance.Before) if (b.Target == target && b.Path == path) return b;
                return null;
            }

            PropertyModification[] now = PrefabUtility.GetPropertyModifications(root) ?? Array.Empty<PropertyModification>();
            var kept = new List<PropertyModification>(now.Length);
            var seen = new HashSet<(int, string)>();
            bool changed = false;
            foreach (PropertyModification m in now)
            {
                int target = m.target != null ? m.target.GetInstanceID() : 0;
                if (!sources.Contains(target) || !IsPosePath(m.propertyPath)) { kept.Add(m); continue; }
                seen.Add((target, m.propertyPath));
                Modification before = BeforeOf(target, m.propertyPath);
                if (before == null) { removed++; changed = true; continue; }
                if (m.value != before.Value) { m.value = before.Value; putBack++; changed = true; }
                kept.Add(m);
            }
            foreach (Modification b in instance.Before)
            {
                if (!sources.Contains(b.Target) || !IsPosePath(b.Path) || seen.Contains((b.Target, b.Path))) continue;
                kept.Add(new PropertyModification
                {
                    target = EditorUtility.InstanceIDToObject(b.Target),
                    propertyPath = b.Path,
                    value = b.Value,
                    objectReference = b.Reference != 0 ? EditorUtility.InstanceIDToObject(b.Reference) : null,
                });
                putBack++;
                changed = true;
            }
            if (!changed) return;
            // Setting the list applies the whole instance from its prefab again, which also undoes every value
            // set by script with no override (a bone posed by another tool, a blendshape weight, a mesh): what
            // the instance shows is kept around the call and put back.
            InstanceState shown = InstanceState.Read(root);
            PrefabUtility.SetPropertyModifications(root, kept.ToArray());
            shown.PutBack();
        }

        /// <summary>What a prefab instance shows that applying it from its prefab again would undo: every Transform's local values, every renderer's mesh and blendshape weights.</summary>
        sealed class InstanceState
        {
            readonly List<(Transform t, int[] bits)> _transforms = new List<(Transform, int[])>();
            readonly List<(SkinnedMeshRenderer smr, Mesh mesh, float[] weights)> _skinned = new List<(SkinnedMeshRenderer, Mesh, float[])>();
            readonly List<(MeshFilter filter, Mesh mesh)> _filters = new List<(MeshFilter, Mesh)>();

            internal static InstanceState Read(GameObject root)
            {
                var state = new InstanceState();
                foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                {
                    var bits = new int[10];
                    PoseRecord.Read(t, bits);
                    state._transforms.Add((t, bits));
                }
                foreach (SkinnedMeshRenderer smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    Mesh mesh = smr.sharedMesh;
                    var weights = new float[mesh != null ? mesh.blendShapeCount : 0];
                    for (int i = 0; i < weights.Length; i++) weights[i] = smr.GetBlendShapeWeight(i);
                    state._skinned.Add((smr, mesh, weights));
                }
                foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>(true)) state._filters.Add((filter, filter.sharedMesh));
                return state;
            }

            internal void PutBack()
            {
                var now = new int[10];
                foreach ((Transform t, int[] bits) in _transforms)
                {
                    if (t == null) continue;
                    PoseRecord.Read(t, now);
                    if (!SameBits(now, bits)) Write(t, bits);
                }
                foreach ((SkinnedMeshRenderer smr, Mesh mesh, float[] weights) in _skinned)
                {
                    if (smr == null) continue;
                    if (smr.sharedMesh != mesh) smr.sharedMesh = mesh;
                    if (mesh == null) continue;
                    for (int i = 0; i < weights.Length && i < mesh.blendShapeCount; i++)
                        if (smr.GetBlendShapeWeight(i) != weights[i]) smr.SetBlendShapeWeight(i, weights[i]);
                }
                foreach ((MeshFilter filter, Mesh mesh) in _filters)
                    if (filter != null && filter.sharedMesh != mesh) filter.sharedMesh = mesh;
            }
        }

        // ── A save while posed ──

        static bool _hooked;
        static readonly Dictionary<int, int[]> _swapped = new Dictionary<int, int[]>();

        static void HookSaveGuard()
        {
            if (_hooked) return;
            _hooked = true;
            EditorSceneManager.sceneSaving += OnSceneSaving;
            EditorSceneManager.sceneSaved += OnSceneSaved;
            PrefabStage.prefabSaving += OnPrefabSaving;
            PrefabStage.prefabSaved += OnPrefabSaved;
        }

        static void UnhookSaveGuard()
        {
            if (!_hooked) return;
            _hooked = false;
            EditorSceneManager.sceneSaving -= OnSceneSaving;
            EditorSceneManager.sceneSaved -= OnSceneSaved;
            PrefabStage.prefabSaving -= OnPrefabSaving;
            PrefabStage.prefabSaved -= OnPrefabSaved;
        }

        internal static void OnSceneSaving(Scene scene, string path) => SwapOut(scene);
        internal static void OnSceneSaved(Scene scene) => SwapIn(scene);
        static void OnPrefabSaving(GameObject contents) { if (contents != null) SwapOut(contents.scene); }
        static void OnPrefabSaved(GameObject contents) { if (contents != null) SwapIn(contents.scene); }

        /// <summary>The recorded bones of <paramref name="scene"/> take their recorded pose for the save; the pose is kept to put back.</summary>
        static void SwapOut(Scene scene)
        {
            bool any = false;
            foreach (Entry entry in Current.Entries)
            {
                if (_swapped.ContainsKey(entry.Id) || !(EditorUtility.InstanceIDToObject(entry.Id) is Transform bone) || bone == null || bone.gameObject.scene != scene) continue;
                var posed = new int[10];
                Read(bone, posed);
                _swapped[entry.Id] = posed;
                Write(bone, entry.Bits);
                any = true;
            }
            // A failed save raises no "saved": the pose comes back on the next editor tick all the same.
            if (any) EditorApplication.delayCall += SwapInAll;
        }

        static void SwapIn(Scene scene)
        {
            var back = new List<int>();
            foreach (KeyValuePair<int, int[]> pair in _swapped)
                if (EditorUtility.InstanceIDToObject(pair.Key) is Transform bone && bone != null && bone.gameObject.scene == scene)
                {
                    Write(bone, pair.Value);
                    back.Add(pair.Key);
                }
            foreach (int id in back) _swapped.Remove(id);
        }

        static void SwapInAll()
        {
            foreach (KeyValuePair<int, int[]> pair in _swapped)
                if (EditorUtility.InstanceIDToObject(pair.Key) is Transform bone && bone != null) Write(bone, pair.Value);
            _swapped.Clear();
        }
    }
}
