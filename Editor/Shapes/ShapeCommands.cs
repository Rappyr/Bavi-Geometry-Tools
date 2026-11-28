using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Shapes
{
    /// <summary>
    /// The only way to change a <see cref="ShapeDocument"/>. Every command reads through the
    /// document's effective-delta rule (working delta first, then committed frame), writes
    /// committed frames or the basis, and keeps ids stable. Nothing here touches a Unity
    /// Mesh; the Mesh Editor projects the document afterwards.
    ///
    /// Rule for every command that rewrites an existing channel's frames: the command's
    /// result wins, so that channel's working delta is cleared. Channels only read as input
    /// keep their working delta.
    /// </summary>
    public static class ShapeCommands
    {
        // ──────────────────────────────────────────────── working state

        /// <summary>
        /// Record the user's current sculpt of a channel (welded delta against the effective
        /// basis). Dirty is true when it differs from the committed final frame.
        /// </summary>
        public static void SetWorkingDelta(ShapeDocument doc, ShapeId id, Vector3[] weldedDelta)
        {
            ShapeChannel c = Require(doc, id);
            if (weldedDelta == null)
            {
                c.WorkingWeldedDelta = null;
                c.Dirty = false;
                return;
            }
            c.WorkingWeldedDelta = weldedDelta;
            c.BasisVersionAtCapture = doc.Basis.Version;
            c.Dirty = !ShapeDocument.WeldedEquals(weldedDelta, doc.GetCommittedWeldedDelta(id));
        }

        public static void ClearWorkingDelta(ShapeDocument doc, ShapeId id)
        {
            ShapeChannel c = Require(doc, id);
            c.WorkingWeldedDelta = null;
            c.Dirty = false;
        }

        /// <summary>Record an uncommitted basis sculpt (welded delta against the committed basis).</summary>
        public static void SetBasisWorkingDelta(ShapeDocument doc, Vector3[] weldedDelta)
        {
            doc.Basis.WorkingWeldedDelta = weldedDelta;
            doc.Basis.HasWorkingDelta = !ShapeFrame.IsZero(weldedDelta, 1e-10f);
        }

        public static void ClearBasisWorkingDelta(ShapeDocument doc)
        {
            doc.Basis.WorkingWeldedDelta = null;
            doc.Basis.HasWorkingDelta = false;
        }

        // ──────────────────────────────────────────────── commit

        /// <summary>
        /// Fold a channel's working delta into its committed final frame. Existing normal and
        /// tangent deltas of that frame are kept (only positions were sculpted). Returns true
        /// when frames changed.
        /// </summary>
        public static bool CommitWorking(ShapeDocument doc, ShapeId id)
        {
            ShapeChannel c = Require(doc, id);
            if (c.WorkingWeldedDelta == null) return false;
            if (!c.Dirty)
            {
                c.WorkingWeldedDelta = null;
                return false;
            }

            Vector3[] dv = ShapeDocument.ExpandWeldedToSplit(c.WorkingWeldedDelta, doc.Weld, doc.SplitCount);
            ShapeFrame committed = c.FinalFrame;
            var frames = new List<ShapeFrame>();
            int frameCount = c.FrameCount;
            for (int f = 0; f < frameCount - 1; f++) frames.Add(c.GetFrame(f).DeepCopy());
            frames.Add(new ShapeFrame(committed?.Weight ?? 100f, dv, committed?.DeltaNormals, committed?.DeltaTangents));

            c.ReplaceFrames(frames);
            c.WorkingWeldedDelta = null;
            c.Dirty = false;
            return true;
        }

        /// <summary>
        /// Fold the basis working delta into the committed basis. Shape frames are not
        /// rewritten: the basis is a new rest pose and shapes ride on top of it. Returns true
        /// when the basis changed.
        /// </summary>
        public static bool CommitBasisWorking(ShapeDocument doc)
        {
            if (!doc.Basis.HasWorkingDelta)
            {
                ClearBasisWorkingDelta(doc);
                return false;
            }

            Vector3[] newPositions = doc.GetEffectiveBasisSplit();
            doc.SetBasisInternal(newPositions, doc.Basis.NormalsSplit);
            ClearBasisWorkingDelta(doc);
            return true;
        }

        // ──────────────────────────────────────────────── structure

        /// <summary>Add an empty channel (all-zero single frame) at the end. Name is made unique.</summary>
        public static ShapeId AddEmpty(ShapeDocument doc, string name)
        {
            name = UniqueName(doc, string.IsNullOrWhiteSpace(name) ? "New Shape" : name);
            var frames = new List<ShapeFrame> { new ShapeFrame(100f, new Vector3[doc.SplitCount]) };
            return doc.AddChannelInternal(ShapeChannel.FromMaterialized(name, frames), -1).Id;
        }

        public static bool Delete(ShapeDocument doc, ShapeId id) => doc.RemoveInternal(id);

        /// <summary>Copy a channel (effective deltas included) under a new name, inserted right after the source.</summary>
        public static ShapeId Duplicate(ShapeDocument doc, ShapeId id, string newName = null)
        {
            ShapeChannel src = Require(doc, id);
            string name = UniqueName(doc, string.IsNullOrWhiteSpace(newName) ? src.Name + "_copy" : newName);

            List<ShapeFrame> frames = src.CopyFrames();
            // The effective (working-first) final frame is what the user sees, so that is what gets copied.
            if (frames.Count > 0)
                frames[frames.Count - 1] = doc.GetEffectiveFinalFrame(id);
            else
                frames.Add(doc.GetEffectiveFinalFrame(id));

            ShapeChannel copy = ShapeChannel.FromMaterialized(name, frames);
            return doc.AddChannelInternal(copy, doc.IndexOf(id) + 1).Id;
        }

        public static bool Rename(ShapeDocument doc, ShapeId id, string newName)
        {
            ShapeChannel c = Require(doc, id);
            if (string.IsNullOrWhiteSpace(newName)) return false;
            newName = newName.Trim();
            if (string.Equals(c.Name, newName, StringComparison.Ordinal)) return false;
            if (doc.ContainsName(newName)) return false;
            c.Name = newName;
            doc.BumpStructure();
            return true;
        }

        /// <summary>Move a channel by one position (-1 up, +1 down).</summary>
        public static bool Move(ShapeDocument doc, ShapeId id, int direction)
        {
            int from = doc.IndexOf(id);
            if (from < 0) return false;
            int to = from + direction;
            if (to < 0 || to >= doc.Channels.Count) return false;
            doc.MoveInternal(from, to);
            return true;
        }

        public static bool MoveTo(ShapeDocument doc, ShapeId id, int index)
        {
            int from = doc.IndexOf(id);
            if (from < 0 || index < 0 || index >= doc.Channels.Count) return false;
            doc.MoveInternal(from, index);
            return true;
        }

        /// <summary>Replace a channel's committed frames outright (its working delta is consumed).</summary>
        public static void ReplaceFrames(ShapeDocument doc, ShapeId id, List<ShapeFrame> frames)
        {
            ShapeChannel c = Require(doc, id);
            c.ReplaceFrames(frames);
            c.WorkingWeldedDelta = null;
            c.Dirty = false;
        }

        /// <summary>
        /// Write a single-frame result under <paramref name="name"/>: replaces the frames of an
        /// existing channel with that name in place (its stack position is kept and its
        /// working delta consumed), otherwise appends a new channel.
        /// </summary>
        public static ShapeId SetOrAdd(ShapeDocument doc, string name, DeltaSet deltas, float weight = 100f)
        {
            var frames = new List<ShapeFrame> { deltas.ToFrame(weight) };
            ShapeChannel existing = doc.FindByName(name);
            if (existing != null)
            {
                ReplaceFrames(doc, existing.Id, frames);
                return existing.Id;
            }
            return doc.AddChannelInternal(ShapeChannel.FromMaterialized(name, frames), -1).Id;
        }

        /// <summary>
        /// Remove every channel whose committed frames are all zero. Shapes added this session
        /// are left alone: an empty one of those is handled by the save decision that keeps or
        /// drops it, so this toggle only reaches shapes the mesh already had. Returns the
        /// removed names.
        /// </summary>
        /// <summary>
        /// Every empty shape of <paramref name="doc"/>, whenever it was added (2.0.93): a new mesh made by
        /// Separate or Duplicate carries every shape of its source, and most move none of its vertices.
        /// An uncommitted sculpt is not empty. Returns the names removed.
        /// </summary>
        public static List<string> StripAllEmpty(ShapeDocument doc)
        {
            var removed = new List<string>();
            for (int i = doc.Channels.Count - 1; i >= 0; i--)
            {
                ShapeChannel c = doc.Channels[i];
                if (c.HasWorkingDelta && c.Dirty) continue;
                if (!c.IsEmpty) continue;
                removed.Add(c.Name);
                doc.RemoveInternal(c.Id);
            }
            removed.Reverse();
            return removed;
        }

        public static List<string> StripEmpty(ShapeDocument doc, ShapeSnapshot baseline)
        {
            var removed = new List<string>();
            for (int i = doc.Channels.Count - 1; i >= 0; i--)
            {
                ShapeChannel c = doc.Channels[i];
                if (baseline == null || !baseline.Contains(c.Id)) continue;   // added this session
                if (c.HasWorkingDelta && c.Dirty) continue;   // uncommitted sculpt: not empty for the user
                if (c.IsEmpty)
                {
                    removed.Add(c.Name);
                    doc.RemoveInternal(c.Id);
                }
            }
            removed.Reverse();
            return removed;
        }

        // ──────────────────────────────────────────────── shape operations

        /// <summary>
        /// Fold a shape into the basis at 100% and replace it in place by its exact inverse
        /// (named <c>name_inverted</c>, made unique), so setting the inverse to 100 undoes the
        /// application. Any uncommitted basis sculpt is folded in first so the delta and the
        /// basis share one reference frame. Other channels keep their deltas (they ride on the
        /// new rest pose). Returns the inverse channel's id (same id as the source).
        /// </summary>
        public static ShapeId ApplyToBasis(ShapeDocument doc, ShapeId id, out string invertedName)
        {
            ShapeChannel c = Require(doc, id);

            CommitBasisWorking(doc);

            int n = doc.SplitCount;
            DeltaSet delta = DeltaSet.FromFrame(doc.GetEffectiveFinalFrame(id), n);
            Vector3[] basisNormals = doc.Basis.NormalsSplit != null && doc.Basis.NormalsSplit.Length == n
                ? doc.Basis.NormalsSplit : null;

            ApplyToBasisResult applied = ShapeMath.ApplyToBasis(doc.Basis.PositionsSplit, basisNormals, delta.DV, delta.DN, delta.DT);
            doc.SetBasisInternal(applied.NewBasisPositions, applied.NewBasisNormals ?? doc.Basis.NormalsSplit);

            invertedName = UniqueName(doc, c.Name + "_inverted", excluding: id);
            c.Name = invertedName;
            ReplaceFrames(doc, id, new List<ShapeFrame> { applied.Inverse.ToFrame(100f) });
            doc.BumpStructure();
            return id;
        }

        /// <summary>Mirror a channel across X into <paramref name="outputName"/> (see <see cref="ShapeMath.Mirror"/>).</summary>
        public static ShapeId Mirror(ShapeDocument doc, ShapeId id, ShapeMirrorDirection direction,
            Vector3[] referencePositionsSplit, float tolerance, string outputName)
        {
            int n = doc.SplitCount;
            DeltaSet src = DeltaSet.FromFrame(doc.GetEffectiveFinalFrame(id), n);
            DeltaSet result = ShapeMath.Mirror(src, referencePositionsSplit ?? doc.Basis.PositionsSplit, tolerance, direction);
            return SetOrAdd(doc, outputName, result);
        }

        /// <summary>Merge two channels (L and R) into one symmetric channel named <paramref name="outputName"/>.</summary>
        public static ShapeId MergeLR(ShapeDocument doc, ShapeId a, ShapeId b,
            Vector3[] referencePositionsSplit, float centerFalloff, string outputName)
        {
            int n = doc.SplitCount;
            DeltaSet da = DeltaSet.FromFrame(doc.GetEffectiveFinalFrame(a), n);
            DeltaSet db = DeltaSet.FromFrame(doc.GetEffectiveFinalFrame(b), n);
            DeltaSet merged = ShapeMath.MergeLR(da, db, referencePositionsSplit ?? doc.Basis.PositionsSplit, centerFalloff);
            return SetOrAdd(doc, outputName, merged);
        }

        /// <summary>Split a channel into left and right halves written under the two names.</summary>
        public static (ShapeId left, ShapeId right) SplitLR(ShapeDocument doc, ShapeId id,
            Vector3[] referencePositionsSplit, float centerFalloff, string nameL, string nameR, float leftSign = 1f)
        {
            int n = doc.SplitCount;
            DeltaSet src = DeltaSet.FromFrame(doc.GetEffectiveFinalFrame(id), n);
            (DeltaSet l, DeltaSet r) = ShapeMath.SplitLR(src, referencePositionsSplit ?? doc.Basis.PositionsSplit, centerFalloff, leftSign);
            ShapeId left = SetOrAdd(doc, nameL, l);
            ShapeId right = SetOrAdd(doc, nameR, r);
            return (left, right);
        }

        /// <summary>
        /// Combine channels at weights (slider scale, 100 = full) into one channel named
        /// <paramref name="outputName"/>, optionally multiplied by a split-space mask.
        /// Returns None when the result has no displacement (nothing is written).
        /// </summary>
        public static ShapeId Mix(ShapeDocument doc, IReadOnlyList<(ShapeId id, float weight)> contributions,
            float[] maskSplit, string outputName)
        {
            DeltaSet mixed = MixToDeltas(doc, contributions, maskSplit);
            if (!mixed.HasDisplacement()) return ShapeId.None;
            return SetOrAdd(doc, outputName, mixed);
        }

        /// <summary>The mix result as deltas without writing it (for previews and split output).</summary>
        public static DeltaSet MixToDeltas(ShapeDocument doc, IReadOnlyList<(ShapeId id, float weight)> contributions, float[] maskSplit)
        {
            int n = doc.SplitCount;
            var inputs = new List<(DeltaSet, float)>(contributions.Count);
            for (int i = 0; i < contributions.Count; i++)
            {
                (ShapeId id, float weight) = contributions[i];
                if (doc.FindById(id) == null || weight == 0f) continue;
                inputs.Add((DeltaSet.FromFrame(doc.GetEffectiveFinalFrame(id), n), weight / 100f));
            }
            DeltaSet mixed = ShapeMath.Mix(inputs, n);
            ShapeMath.ApplyMask(mixed, maskSplit);
            return mixed;
        }

        // ──────────────────────────────────────────────── revert (save dialog)

        /// <summary>Restore a channel's name and frames from the snapshot and drop its working delta.</summary>
        public static bool RevertChannel(ShapeDocument doc, ShapeSnapshot snapshot, ShapeId id)
        {
            ShapeChannel c = doc.FindById(id);
            ShapeSnapshot.Entry entry = snapshot?.Find(id);
            if (c == null || entry == null) return false;

            List<ShapeFrame> frames = entry.CopyFrames();
            RequireSplitLength(doc, frames, entry.Name, "revert");
            if (!string.Equals(c.Name, entry.Name, StringComparison.Ordinal) && !doc.ContainsName(entry.Name))
                c.Name = entry.Name;
            c.ReplaceFrames(frames);
            c.FrameVersion = entry.FrameVersion;
            c.WorkingWeldedDelta = null;
            c.Dirty = false;
            doc.BumpStructure();
            return true;
        }

        /// <summary>Re-add a removed channel from the snapshot, next to its nearest surviving former neighbour.</summary>
        public static bool RestoreRemoved(ShapeDocument doc, ShapeSnapshot snapshot, ShapeId id)
        {
            if (doc.FindById(id) != null) return false;
            ShapeSnapshot.Entry entry = snapshot?.Find(id);
            if (entry == null) return false;
            if (doc.ContainsName(entry.Name)) return false;

            int insertAt = 0;
            for (int i = entry.Index - 1; i >= 0; i--)
            {
                int existing = doc.IndexOf(snapshot.Entries[i].Id);
                if (existing >= 0) { insertAt = existing + 1; break; }
            }

            List<ShapeFrame> frames = entry.CopyFrames();
            RequireSplitLength(doc, frames, entry.Name, "restore");
            ShapeChannel restored = ShapeChannel.FromMaterialized(entry.Name, frames);
            restored.Id = id;
            restored.FrameVersion = entry.FrameVersion;
            doc.ReinsertInternal(restored, insertAt);
            return true;
        }

        /// <summary>Restore the snapshot basis and drop any basis working delta. Shape frames are untouched.</summary>
        public static bool RevertBasis(ShapeDocument doc, ShapeSnapshot snapshot)
        {
            if (snapshot == null) return false;
            // A baseline of another length is an error, not "nothing to revert": the caller would
            // write the basis the user asked to put back (Docs/24, the silent drops).
            if (snapshot.BasisPositionsSplit == null || snapshot.BasisPositionsSplit.Length != doc.SplitCount
                || (snapshot.BasisNormalsSplit != null && snapshot.BasisNormalsSplit.Length > 0 && snapshot.BasisNormalsSplit.Length != doc.SplitCount))
                throw new InvalidOperationException(
                    $"The baseline basis has {snapshot.BasisPositionsSplit?.Length ?? 0} positions; the document has {doc.SplitCount} vertices. " +
                    "The basis was not reverted.");
            doc.SetBasisInternal((Vector3[])snapshot.BasisPositionsSplit.Clone(), (Vector3[])snapshot.BasisNormalsSplit.Clone());
            doc.Basis.Version = snapshot.BasisVersion;
            ClearBasisWorkingDelta(doc);
            return true;
        }

        // ──────────────────────────────────────────────── names

        /// <summary>A name not used by any channel: the base, then base2, base3, … (<c>_copy</c>, <c>_copy2</c> style).</summary>
        public static string UniqueName(ShapeDocument doc, string baseName, ShapeId excluding = default)
        {
            bool Taken(string n)
            {
                ShapeChannel c = doc.FindByName(n);
                return c != null && c.Id != excluding;
            }
            if (!Taken(baseName)) return baseName;
            int suffix = 2;
            while (Taken(baseName + suffix)) suffix++;
            return baseName + suffix;
        }

        /// <summary>
        /// Frames put back from a snapshot must have one delta per split vertex of the document.
        /// Until 2.0.30 a revert put back frames of any length, and the projection then left them
        /// out without a word (Docs/24, the silent drops).
        /// </summary>
        static void RequireSplitLength(ShapeDocument doc, List<ShapeFrame> frames, string shape, string action)
        {
            int n = doc.SplitCount;
            for (int f = 0; f < frames.Count; f++)
            {
                ShapeFrame frame = frames[f];
                if (frame == null) continue;
                int length = frame.DeltaVertices?.Length ?? n;
                if (length != n || (frame.DeltaNormals != null && frame.DeltaNormals.Length != n)
                    || (frame.DeltaTangents != null && frame.DeltaTangents.Length != n))
                    throw new InvalidOperationException(
                        $"Frame {f} of shape '{shape}' in the baseline has {length} vertices; the document has {n}. " +
                        $"The {action} did not happen.");
            }
        }

        static ShapeChannel Require(ShapeDocument doc, ShapeId id)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            ShapeChannel c = doc.FindById(id);
            if (c == null) throw new ArgumentException($"No shape channel with {id}.", nameof(id));
            return c;
        }
    }
}
