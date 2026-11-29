using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// THE SKIN EACH MESH OF AN EDIT IS DRAWN WITH, read once at a stroke's press (2.0.85; SculptTools/GrabStroke.cs,
    /// SculptTools/TwinLimit.cs): each posed mesh's display weights and bone frames
    /// (SkinnedDisplayProvider.TryReadSkin) and its edit-to-local matrix. Since Grab writes through each vertex's own
    /// frame with one mesh too, a 20 cm Elastic Grab asks for 36,000 frames at its press.
    /// MeshEditorSession.UsableEditToWorldOfSplit builds each through Matrix4x4's column methods and inverts it with
    /// Unity's general 4x4 inverse: 0.8 µs a frame, 30 ms of that press on the 80k benchmark mesh. Here the same frame
    /// is blended field by field and inverted as the affine map it is.
    ///
    /// | Step | The same as | How |
    /// |---|---|---|
    /// | The frame | MeshEditorSession.ComputeVertexEditToWorld | The provider's blend (SkinnedDisplayProvider.ComputeVertexBoneMatrix): the same products and sums in the same order, the bottom row (0,0,0,1), times the mesh's edit-to-local with several meshes (skipped where that is the identity) |
    /// | Usable | SkinFrameGuard.IsInvertible | Called on that frame. An unusable one goes the session's way (UsableEditToWorldOfSplit), so the fallback and its Console line stay in one place |
    /// | The inverse | Matrix4x4.inverse | The 3x3 part by cofactors in double, the translation from it: equal to rounding |
    /// | A mesh that is not posed | The same | Its one frame, inverted once per press by Matrix4x4.inverse, so the same bits |
    ///
    /// Inside a mesh view nothing is read, and every frame goes the session's way.
    /// </summary>
    internal sealed class PressSkin
    {
        sealed class MeshSkin
        {
            public BoneWeight[] Weights;      // per split vertex of the mesh, as the picture was skinned; null: not posed
            public Matrix4x4[] BoneFrames;    // per bone index: bone.localToWorldMatrix * bindpose
            public Matrix4x4 EditToLocal;
            public bool EditIsLocal;          // EditToLocal is the identity
            public int SplitOffset;
            public MeshEditOwner Owner;       // null with one mesh
            public bool UnposedRead, UnposedUsable;
            public bool KnownUnposed;         // no posed skin is drawn for it (P off, or no provider): one frame draws it
            public Matrix4x4 UnposedInverse;
            public Matrix4x4[] Single;        // per bone index: the inverse of that bone's frame alone, where SingleState is 1
            public sbyte[] SingleState;       // 0 not yet worked out, 1 usable, 2 not
        }

        MeshSkin[] _meshes;
        int[] _splitOwners;
        EditableMeshData _data;

        /// <summary>Read the skin of every mesh of <paramref name="session"/>'s edit as the picture at this press draws it.</summary>
        internal void Read(MeshEditorSession session)
        {
            Release();
            if (session == null || session.InOwnerContext || session.EditData == null) return;
            _data = session.EditData;
            MeshEditSet set = session.EditSet;
            if (set == null || set.Owners.Count < 2)
            {
                var one = new MeshSkin { EditToLocal = Matrix4x4.identity, EditIsLocal = true };
                if (session.SkinnedDisplayActive && session.SkinnedDisplay != null
                    && session.SkinnedDisplay.TryReadSkin(out BoneWeight[] weights, out Matrix4x4[] frames))
                {
                    one.Weights = weights;
                    one.BoneFrames = frames;
                }
                // Drawn posed but its skin not read: not known to be one frame (TryEditToWorld then declines).
                one.KnownUnposed = one.Weights == null && !session.SkinnedDisplayActive;
                _meshes = new[] { one };
                return;
            }
            if (_data.SplitOwners == null || _data.OwnerSplitOffsets == null) { _data = null; return; }
            _splitOwners = _data.SplitOwners;
            _meshes = new MeshSkin[set.Owners.Count];
            for (int o = 0; o < _meshes.Length; o++)
            {
                MeshEditOwner owner = set.Owners[o];
                var mesh = new MeshSkin
                {
                    Owner = owner,
                    EditToLocal = owner.EditToLocal,
                    EditIsLocal = owner.EditToLocal.isIdentity,
                    SplitOffset = o < _data.OwnerSplitOffsets.Length ? _data.OwnerSplitOffsets[o] : 0,
                };
                // The provider ComputeVertexEditToWorld would ask: only with P on, only one that draws.
                Rendering.SkinnedDisplayProvider provider = session.UseSkinnedDisplay ? set.DisplayProviderOf(o) : null;
                if (provider != null && provider.TryReadSkin(out BoneWeight[] weights, out Matrix4x4[] frames))
                {
                    mesh.Weights = weights;
                    mesh.BoneFrames = frames;
                }
                mesh.KnownUnposed = provider == null;
                _meshes[o] = mesh;
            }
        }

        /// <summary>Let go of the press's arrays.</summary>
        internal void Release()
        {
            _meshes = null;
            _splitOwners = null;
            _data = null;
        }

        MeshSkin MeshOfSplit(int split, out int local)
        {
            local = split;
            if (_meshes == null) return null;
            int owner = 0;
            if (_splitOwners != null)
            {
                if ((uint)split >= (uint)_splitOwners.Length) return null;
                owner = _splitOwners[split];
            }
            if ((uint)owner >= (uint)_meshes.Length) return null;
            MeshSkin mesh = _meshes[owner];
            local = split - mesh.SplitOffset;
            return mesh;
        }

        /// <summary>
        /// The skin of split vertex <paramref name="split"/>: its four bone weights and its mesh's bone frames.
        /// False when its mesh is not posed (or nothing was read).
        /// </summary>
        internal bool TrySkinOf(int split, out BoneWeight weights, out Matrix4x4[] boneFrames)
        {
            weights = default;
            boneFrames = null;
            MeshSkin mesh = MeshOfSplit(split, out int local);
            if (mesh == null || mesh.Weights == null || (uint)local >= (uint)mesh.Weights.Length) return false;
            weights = mesh.Weights[local];
            boneFrames = mesh.BoneFrames;
            return true;
        }

        /// <summary>
        /// The inverse of the frame that draws split vertex <paramref name="split"/> (world to edit space), as
        /// MeshEditorSession.UsableEditToWorldOfSplit's inverse would be when that frame is usable. False when the
        /// frame cannot be inverted or was not read: then ask the session, whose rule decides the fallback.
        /// </summary>
        internal bool TryWorldToEdit(int split, out Matrix4x4 worldToEdit)
        {
            worldToEdit = default;
            MeshSkin mesh = MeshOfSplit(split, out int local);
            if (mesh == null) return false;
            if (mesh.Weights == null)
            {
                // Not posed: one frame draws the whole mesh (ComputeVertexEditToWorld's unposed answer).
                if (mesh.Owner == null || mesh.Owner.LocalData == null) return false;
                if (!mesh.UnposedRead)
                {
                    mesh.UnposedRead = true;
                    Matrix4x4 frame = mesh.Owner.LocalData.LocalToWorld * mesh.EditToLocal;
                    mesh.UnposedUsable = SkinFrameGuard.IsInvertible(frame);
                    if (mesh.UnposedUsable) mesh.UnposedInverse = frame.inverse;
                }
                if (!mesh.UnposedUsable) return false;
                worldToEdit = mesh.UnposedInverse;
                return true;
            }
            if ((uint)local >= (uint)mesh.Weights.Length) return false;
            ref readonly BoneWeight bw = ref mesh.Weights[local];
            if (bw.weight0 == 1f && !(bw.weight1 > 0f) && !(bw.weight2 > 0f) && !(bw.weight3 > 0f))
            {
                // One bone at full weight: the blend is that bone's frame itself, so its inverse serves every such vertex.
                int bone = bw.boneIndex0;
                if (mesh.Single == null) { mesh.Single = new Matrix4x4[mesh.BoneFrames.Length]; mesh.SingleState = new sbyte[mesh.BoneFrames.Length]; }
                if (mesh.SingleState[bone] == 0)
                    mesh.SingleState[bone] = InverseOfFrame(mesh, bw, out mesh.Single[bone]) ? (sbyte)1 : (sbyte)2;
                if (mesh.SingleState[bone] != 1) return false;
                worldToEdit = mesh.Single[bone];
                return true;
            }
            return InverseOfFrame(mesh, bw, out worldToEdit);
        }

        /// <summary>
        /// The frame that draws split vertex <paramref name="split"/> (edit space to world), as
        /// MeshEditorSession.UsableEditToWorldOfSplit gives it when that frame is usable, for placing a mirror image
        /// (ImagePlacement). For a posed mesh: its blend times the mesh's edit-to-local, field by field as
        /// ComputeVertexEditToWorld. False when the mesh is not posed (then <paramref name="unposedMesh"/> names it, so
        /// the caller can ask the session once for that mesh's one frame), when the frame is unusable, or when nothing
        /// was read (<paramref name="unposedMesh"/> -1): then ask the session, whose rule decides the fallback.
        /// </summary>
        internal bool TryEditToWorld(int split, out Matrix4x4 editToWorld, out int unposedMesh)
        {
            editToWorld = default;
            unposedMesh = -1;
            MeshSkin mesh = MeshOfSplit(split, out int local);
            if (mesh == null) return false;
            if (mesh.Weights == null)
            {
                // One frame for the whole mesh only when no posed skin is drawn for it; a skin that could not be read
                // leaves every vertex to the session (the cold review, 2026-11-29).
                if (mesh.KnownUnposed)
                    unposedMesh = _splitOwners != null && (uint)split < (uint)_splitOwners.Length ? _splitOwners[split] : 0;
                return false;
            }
            if ((uint)local >= (uint)mesh.Weights.Length) return false;
            Matrix4x4 skin = Blend(mesh.Weights[local], mesh.BoneFrames);
            if (!mesh.EditIsLocal) skin = skin * mesh.EditToLocal;
            if (!SkinFrameGuard.IsInvertible(skin)) return false;
            editToWorld = skin;
            return true;
        }

        /// <summary>
        /// An upper bound on how far any frame of this press stretches a bind-space offset: the largest Frobenius norm
        /// of a bone frame's 3x3 part (a blend of frames with weights summing to 1 stretches no more), times the
        /// mesh's edit-to-local; <paramref name="unposed"/> for a mesh that is not posed. At least 1e-6.
        /// </summary>
        internal float StretchBound(float unposed)
        {
            float bound = unposed;
            if (_meshes != null)
                foreach (MeshSkin mesh in _meshes)
                {
                    if (mesh?.BoneFrames == null || mesh.Weights == null) continue;
                    float local = mesh.EditIsLocal ? 1f : Frobenius(mesh.EditToLocal);
                    float largest = 0f;
                    foreach (Matrix4x4 f in mesh.BoneFrames) largest = Mathf.Max(largest, Frobenius(f));
                    bound = Mathf.Max(bound, largest * local);
                }
            return Mathf.Max(bound, 1e-6f);
        }

        static float Frobenius(in Matrix4x4 m)
            => Mathf.Sqrt(m.m00 * m.m00 + m.m01 * m.m01 + m.m02 * m.m02 + m.m10 * m.m10 + m.m11 * m.m11 + m.m12 * m.m12
                          + m.m20 * m.m20 + m.m21 * m.m21 + m.m22 * m.m22);

        static bool InverseOfFrame(MeshSkin mesh, in BoneWeight bw, out Matrix4x4 worldToEdit)
        {
            Matrix4x4 skin = Blend(bw, mesh.BoneFrames);
            if (!mesh.EditIsLocal) skin = skin * mesh.EditToLocal;
            return TryInverseAffine(skin, out worldToEdit);
        }

        /// <summary>
        /// SkinFrameGuard.IsInvertible's test, written out on the matrix's fields in the same order (the same
        /// decision), then <see cref="InverseAffine"/>. False for a frame that test refuses.
        /// </summary>
        internal static bool TryInverseAffine(in Matrix4x4 m, out Matrix4x4 inverse)
        {
            inverse = default;
            float l0 = (float)System.Math.Sqrt(m.m00 * m.m00 + m.m10 * m.m10 + m.m20 * m.m20);
            float l1 = (float)System.Math.Sqrt(m.m01 * m.m01 + m.m11 * m.m11 + m.m21 * m.m21);
            float l2 = (float)System.Math.Sqrt(m.m02 * m.m02 + m.m12 * m.m12 + m.m22 * m.m22);
            float larger = l1 > l2 ? l1 : l2;
            float scale = l0 > larger ? l0 : larger;
            if (!(scale > 0f) || float.IsInfinity(scale)) return false;
            // (column 0 × column 1) · column 2, as Vector3.Cross and Vector3.Dot order it.
            float kx = m.m10 * m.m21 - m.m20 * m.m11, ky = m.m20 * m.m01 - m.m00 * m.m21, kz = m.m00 * m.m11 - m.m10 * m.m01;
            float determinant = kx * m.m02 + ky * m.m12 + kz * m.m22;
            if (float.IsNaN(determinant) || float.IsInfinity(determinant)) return false;
            if (!(System.Math.Abs(determinant) > SkinFrameGuard.MinConditioning * scale * scale * scale)) return false;
            inverse = InverseAffine(m);
            return true;
        }

        /// <summary>
        /// SUM w_i F_i over the four influences, with the bottom row (0,0,0,1): SkinnedDisplayProvider's blend,
        /// field by field in its order (the first influence always, the others where they weigh something). The
        /// provider's tables cover every bone index its weights name.
        /// </summary>
        internal static Matrix4x4 Blend(in BoneWeight bw, Matrix4x4[] frames)
        {
            Matrix4x4 r;
            Matrix4x4 f = frames[bw.boneIndex0];
            float w = bw.weight0;
            r.m00 = f.m00 * w; r.m01 = f.m01 * w; r.m02 = f.m02 * w; r.m03 = f.m03 * w;
            r.m10 = f.m10 * w; r.m11 = f.m11 * w; r.m12 = f.m12 * w; r.m13 = f.m13 * w;
            r.m20 = f.m20 * w; r.m21 = f.m21 * w; r.m22 = f.m22 * w; r.m23 = f.m23 * w;
            r.m30 = 0f; r.m31 = 0f; r.m32 = 0f; r.m33 = 1f;
            if (bw.weight1 > 0f) Add(ref r, frames[bw.boneIndex1], bw.weight1);
            if (bw.weight2 > 0f) Add(ref r, frames[bw.boneIndex2], bw.weight2);
            if (bw.weight3 > 0f) Add(ref r, frames[bw.boneIndex3], bw.weight3);
            return r;
        }

        static void Add(ref Matrix4x4 r, in Matrix4x4 f, float w)
        {
            r.m00 += f.m00 * w; r.m01 += f.m01 * w; r.m02 += f.m02 * w; r.m03 += f.m03 * w;
            r.m10 += f.m10 * w; r.m11 += f.m11 * w; r.m12 += f.m12 * w; r.m13 += f.m13 * w;
            r.m20 += f.m20 * w; r.m21 += f.m21 * w; r.m22 += f.m22 * w; r.m23 += f.m23 * w;
        }

        /// <summary>
        /// The point an affine map (bottom row 0,0,0,1) takes to <paramref name="y"/>: <c>x = L^-1 (y - t)</c>, by
        /// cofactors in double, with no matrix built. False for a map SkinFrameGuard would refuse (the same test as
        /// <see cref="TryInverseAffine"/>).
        /// </summary>
        internal static bool TrySolveAffine(in Matrix4x4 m, Vector3 y, out Vector3 x)
        {
            x = default;
            float l0 = (float)System.Math.Sqrt(m.m00 * m.m00 + m.m10 * m.m10 + m.m20 * m.m20);
            float l1 = (float)System.Math.Sqrt(m.m01 * m.m01 + m.m11 * m.m11 + m.m21 * m.m21);
            float l2 = (float)System.Math.Sqrt(m.m02 * m.m02 + m.m12 * m.m12 + m.m22 * m.m22);
            float larger = l1 > l2 ? l1 : l2;
            float scale = l0 > larger ? l0 : larger;
            if (!(scale > 0f) || float.IsInfinity(scale)) return false;
            float kx = m.m10 * m.m21 - m.m20 * m.m11, ky = m.m20 * m.m01 - m.m00 * m.m21, kz = m.m00 * m.m11 - m.m10 * m.m01;
            float determinant = kx * m.m02 + ky * m.m12 + kz * m.m22;
            if (float.IsNaN(determinant) || float.IsInfinity(determinant)) return false;
            if (!(System.Math.Abs(determinant) > SkinFrameGuard.MinConditioning * scale * scale * scale)) return false;
            double a = m.m00, b = m.m01, c = m.m02;
            double d = m.m10, e = m.m11, f = m.m12;
            double g = m.m20, h = m.m21, i = m.m22;
            double px = (double)y.x - m.m03, py = (double)y.y - m.m13, pz = (double)y.z - m.m23;
            double ca = e * i - f * h, cb = f * g - d * i, cc = d * h - e * g;
            double inverseDeterminant = 1.0 / (a * ca + b * cb + c * cc);
            x.x = (float)((ca * px + (c * h - b * i) * py + (b * f - c * e) * pz) * inverseDeterminant);
            x.y = (float)((cb * px + (a * i - c * g) * py + (c * d - a * f) * pz) * inverseDeterminant);
            x.z = (float)((cc * px + (b * g - a * h) * py + (a * e - b * d) * pz) * inverseDeterminant);
            return true;
        }

        /// <summary>The inverse of an affine map (bottom row 0,0,0,1): its 3x3 part by cofactors, in double, and the translation that undoes it.</summary>
        internal static Matrix4x4 InverseAffine(in Matrix4x4 m)
        {
            double a = m.m00, b = m.m01, c = m.m02;
            double d = m.m10, e = m.m11, f = m.m12;
            double g = m.m20, h = m.m21, i = m.m22;
            double ca = e * i - f * h, cb = f * g - d * i, cc = d * h - e * g;
            double inverseDeterminant = 1.0 / (a * ca + b * cb + c * cc);
            double r00 = ca * inverseDeterminant, r01 = (c * h - b * i) * inverseDeterminant, r02 = (b * f - c * e) * inverseDeterminant;
            double r10 = cb * inverseDeterminant, r11 = (a * i - c * g) * inverseDeterminant, r12 = (c * d - a * f) * inverseDeterminant;
            double r20 = cc * inverseDeterminant, r21 = (b * g - a * h) * inverseDeterminant, r22 = (a * e - b * d) * inverseDeterminant;
            double tx = m.m03, ty = m.m13, tz = m.m23;
            Matrix4x4 r;
            r.m00 = (float)r00; r.m01 = (float)r01; r.m02 = (float)r02; r.m03 = (float)-(r00 * tx + r01 * ty + r02 * tz);
            r.m10 = (float)r10; r.m11 = (float)r11; r.m12 = (float)r12; r.m13 = (float)-(r10 * tx + r11 * ty + r12 * tz);
            r.m20 = (float)r20; r.m21 = (float)r21; r.m22 = (float)r22; r.m23 = (float)-(r20 * tx + r21 * ty + r22 * tz);
            r.m30 = 0f; r.m31 = 0f; r.m32 = 0f; r.m33 = 1f;
            return r;
        }
    }
}
