using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEngine;

namespace BaviGeometry.WeightTransfer
{
    /// <summary>
    /// ⋮ ▸ Measure Clipping on the GPU (2026-11-19, the owner: "implement in the viewer"): the first way's count (the same
    /// answers, <see cref="ClippingGpu"/>) measured on the graphics card, for the picture's own check and for Check Clipping.
    /// Docs/06, "Measure Clipping on the GPU".
    ///
    /// | Part | Where |
    /// |---|---|
    /// | The skins (each shown mesh, its weights now and the generated ones), the body's parts and tree | The card, made once, again when the meshes, the generation, the hidden meshes or the Active Shapes change |
    /// | Each moment: the skeleton posed, the bones' matrices | The CPU (1.5 ms) |
    /// | Posing, the tree's refit, the measure | The card; only the points inside come back |
    /// | Leave Out Clipping of the Matching Pose | The matching pose measured on the card once; the 1 mm rule on the card |
    /// | Count Only Clipping Through Back Faces | On the card: each point's front from its faces, two rays against the body's tree |
    /// | Count Only Clipping That Can Be Seen | On the card: the occluders (the body and each shown mesh, both weights) as two trees refitted each moment, the 64 directions' rays |
    /// | Count Clipping Inside Faces | On the card: points about 2 mm apart inside each face, measured where the face's corners are outside and near enough that its middle could be inside; one inside marks its face's corners |
    ///
    /// Anything the card cannot do (no compute shaders, a body's tree too deep) falls back to the CPU's count, said once in
    /// the console.
    /// </summary>
    public partial class WeightTransferWindow
    {
        [SerializeField] bool _clipGpu = true;   // on by default since 2026-11-19 (the owner's pick for C-1)
        // ⋮ ▸ Count Clipping Inside Faces (2026-11-19, step 2 of the route): points across each large face measured too, so a
        // face whose middle is inside while its corners are outside counts (its corners marked). On the GPU only; off by default.
        [SerializeField] bool _clipFaces;
        GpuSession _gpu;
        bool _gpuFailed;
        // Check Clipping by Joint Turn's moments, kept for the animation (they do not depend on the weights).
        readonly Dictionary<string, JointTurnMoments.Plan> _planKept = new Dictionary<string, JointTurnMoments.Plan>();

        // The Current weights' answers at each moment a Check measured, kept while nothing they depend on changes (2026-11-19:
        // a new Generate changes only the generated weights, so the next Check measures those alone). Per mesh: each vertex
        // inside, why it was left out (0: counted), how deep.
        readonly Dictionary<float, Dictionary<SkinnedMeshRenderer, (int[] Vertex, byte[] Why, float[] Depth)>> _currentKept =
            new Dictionary<float, Dictionary<SkinnedMeshRenderer, (int[], byte[], float[])>>();
        string _currentKeptKey;

        /// <summary>What the Current weights' answers depend on: the body, each shown mesh and its weights now, the shapes, the matching pose, the filters, the animation.</summary>
        string CurrentKey()
        {
            var key = new System.Text.StringBuilder()
                .Append(_viewBody.Mesh.GetInstanceID()).Append('|')
                .Append(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_viewBody.Parts)).Append('|')
                .Append(_stampNow.TryGetValue("Active Shapes", out string a) ? a : "").Append('|')
                .Append(_beforeKey).Append('|').Append(TransferPoseName()).Append('|')
                .Append(_clipStill).Append(_clipBackFaces).Append(_clipSeen).Append(_clipFaces).Append('|')
                .Append(ShownTestPose()?.Name);
            foreach (ViewMesh m in _viewMeshes)
                key.Append('|').Append(m.Renderer.GetInstanceID()).Append(m.Hidden ? 'h' : 's')
                   .Append(m.Start != null ? m.Start.GetInstanceID() : 0).Append(':').Append(m.Weld?.WeldedCount ?? 0);
            return key.ToString();
        }

        /// <summary>The count measured on the card now: on, possible, and not with a count it cannot do.</summary>
        bool UseGpu => _clipGpu && !_viewShowThrough && !_gpuFailed && ClippingGpu.Supported;

        sealed class GpuSession : IDisposable
        {
            public string Key;
            public ClippingGpu Gpu;
            public ClippingGpu.SkinData Body;
            public List<ClippingGpu.SkinData> Skins;
            public List<(ViewMesh Mesh, bool Gen)> Order;
            public int[] Offset;           // each skin's first point
            public int Split;              // the points of the weights now (the first block; the generated after them)
            public int CurrentSkins;
            public int[] Owner;            // each point's skin
            public string StillKey;
            public float[] Still;          // each point's signed distance in the matching pose
            public ClippingBody Front;     // Count Only Clipping Through Back Faces: the body, moved to each moment
            public bool FacesMade;         // Count Clipping Inside Faces: the faces' points made (once a session)

            public void Dispose() => Gpu?.Dispose();
        }

        string GpuKey()
        {
            var key = new System.Text.StringBuilder()
                .Append(_viewBody.Mesh.GetInstanceID()).Append('|')
                .Append(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_viewBody.Parts)).Append('|')
                .Append(_stampNow.TryGetValue("Active Shapes", out string a) ? a : "").Append('|')
                .Append(_viewGen?.At.Ticks);
            foreach (ViewMesh m in _viewMeshes)
                key.Append('|').Append(m.Renderer.GetInstanceID()).Append(m.Hidden ? 'h' : 's')
                   .Append(m.Start != null ? m.Start.GetInstanceID() : 0).Append(':')
                   .Append(m.Gen?.GeneratedMesh != null ? m.Gen.GeneratedMesh.GetInstanceID() : 0).Append(':')
                   .Append(m.Weld?.WeldedCount ?? 0);
            return key.ToString();
        }

        /// <summary>The session for the meshes on show (made again when they change); false, and the CPU's count from then on, when the card cannot.</summary>
        bool EnsureGpu()
        {
            if (_viewBody?.Parts == null || _viewSkeleton == null) return false;
            string key = GpuKey();
            if (_gpu != null && _gpu.Key == key) return true;
            _gpu?.Dispose();
            _gpu = null;
            try
            {
                if (!GpuSkins(out ClippingGpu.SkinData body, out List<ClippingGpu.SkinData> skins, out List<(ViewMesh, bool)> order, out int[] bones))
                    throw new InvalidOperationException("a mesh's weights or its copy could not be read");
                var session = new GpuSession { Key = key, Body = body, Skins = skins, Order = order, Gpu = new ClippingGpu(_viewBody.Parts, _viewBody.Positions) };
                session.Offset = new int[skins.Count + 1];
                for (int k = 0; k < skins.Count; k++) session.Offset[k + 1] = session.Offset[k] + skins[k].Base.Length;
                while (session.CurrentSkins < order.Count && !order[session.CurrentSkins].Item2) session.CurrentSkins++;
                session.Split = session.Offset[session.CurrentSkins];
                session.Owner = new int[session.Offset[skins.Count]];
                for (int k = 0; k < skins.Count; k++)
                    for (int i = session.Offset[k]; i < session.Offset[k + 1]; i++) session.Owner[i] = k;
                session.Gpu.SetSkins(body, skins, bones);
                // The points' order on the card (near points together), from the pose now.
                session.Gpu.Pose(GpuMatrices(body, skins, order));
                session.Gpu.SetOrder(session.Gpu.PosedPoints(), session.Split);
                // The filters' meshes: each skin's triangles; the occluders as the viewer's (the body and each shown mesh, the
                // generated weights where the mesh has them).
                var triangles = new List<int[]>();
                var mask = new List<int>();
                var test = new List<int>();
                foreach ((ViewMesh m, bool gen) in order)
                {
                    triangles.Add(m.WeldedTriangles);
                    mask.Add(gen ? 2 : m.Gen != null ? 1 : 3);
                    test.Add(gen ? 1 : 0);
                }
                session.Gpu.SetFilterMeshes(triangles, mask, test);
                _gpu = session;
                return true;
            }
            catch (Exception e)
            {
                _gpuFailed = true;
                Debug.LogWarning("[Weight Transfer] Measure Clipping on the GPU: " + e.Message + ". Clipping is measured on the CPU.");
                return false;
            }
        }

        /// <summary>Leave Out Clipping of the Matching Pose: each point's signed distance there, measured on the card once a matching pose.</summary>
        void GpuStill()
        {
            if (!_clipStill || _gpu == null) return;
            string key = _beforeKey + "|" + TransferPoseName() + "|" + _clipFaces;
            if (_gpu.Still != null && _gpu.StillKey == key) return;
            PoseSkeleton(withTest: false);
            _gpu.Gpu.UseFaces = _clipFaces;
            _gpu.Gpu.Pose(GpuMatrices(_gpu.Body, _gpu.Skins, _gpu.Order));
            _gpu.Still = _gpu.Gpu.MeasurePosedAll();
            _gpu.Gpu.SetStill(_gpu.Still);
            _gpu.StillKey = key;
        }

        /// <summary>
        /// The pose now measured on the card: each mesh's results (its weights now and the generated ones) as the CPU's count
        /// gives them, with Leave Out Clipping of the Matching Pose and Count Only Clipping Through Back Faces. In the
        /// picture's own check (<paramref name="picture"/>) the CPU's bake gives the positions for the filters and each mesh's
        /// areas; in Check Clipping they are read back only for the back faces. False when the card cannot (the caller measures on the CPU).
        /// </summary>
        bool GpuMeasureNow(bool picture) => GpuMeasureNow(picture, null);

        /// <summary>As above; in Check Clipping, <paramref name="moment"/>: the Current weights' answers kept for it are taken, and the generated weights' points measured alone.</summary>
        bool GpuMeasureNow(bool picture, float? moment)
        {
            if (!EnsureGpu()) return false;
            if (_clipFaces && !_gpu.FacesMade)
            {
                // From the matching pose, so each animation's Check has the same points.
                PoseSkeleton(withTest: false);
                _gpu.Gpu.Pose(GpuMatrices(_gpu.Body, _gpu.Skins, _gpu.Order));
                _gpu.Gpu.SetFacePoints(FaceSpacing);
                _gpu.FacesMade = true;
            }
            GpuStill();
            PoseSkeleton();
            ClippingGpu gpu = _gpu.Gpu;
            gpu.FilterStill = _clipStill && _gpu.Still != null;
            gpu.FilterFront = _clipBackFaces;
            gpu.FilterSeen = _clipSeen;
            gpu.UseFaces = _clipFaces;
            gpu.Pose(GpuMatrices(_gpu.Body, _gpu.Skins, _gpu.Order));
            string currentKey = moment != null ? CurrentKey() : null;
            if (currentKey != null && currentKey != _currentKeptKey)
            {
                _currentKept.Clear();
                _currentKeptKey = currentKey;
            }
            Dictionary<SkinnedMeshRenderer, (int[] Vertex, byte[] Why, float[] Depth)> kept = null;
            bool fromKept = moment != null && _currentKept.TryGetValue(moment.Value, out kept);
            // Kept: the generated block alone (the points after the split).
            gpu.MeasureInsideStart(0, generatedOnly: fromKept);
            gpu.MeasureInsideEnd(0, out int[] index, out float[] signed, out byte[] leftOut);

            int skins = _gpu.Skins.Count;
            bool filtered = _clipStill || _clipBackFaces || _clipSeen;
            var results = new ClippingResult[skins];
            for (int k = 0; k < skins; k++)
            {
                results[k] = ClippingResult.None(_gpu.Skins[k].Base.Length);
                if (filtered) results[k].LeftOut = new byte[_gpu.Skins[k].Base.Length];
            }
            for (int h = 0; h < index.Length; h++)
            {
                int i = index[h];
                if (i < 0) continue;
                if (i >= gpu.RealPoints)
                {
                    // A face's point inside (Count Clipping Inside Faces), not left out: its face's three corners count, as deep
                    // as it is. Its corners were outside (only then is it measured).
                    if (leftOut[h] != ClippingResult.LeftOutNone || i - gpu.RealPoints >= gpu.FacePointCount) continue;
                    gpu.SampleCorners(i - gpu.RealPoints, out int ca, out int cb, out int cc);
                    foreach (int corner in new[] { ca, cb, cc })
                    {
                        if (corner < 0 || corner >= _gpu.Owner.Length) continue;
                        int ck = _gpu.Owner[corner];
                        int cv = corner - _gpu.Offset[ck];
                        ClippingResult cr = results[ck];
                        if (cr.LeftOut != null && cr.LeftOut[cv] != ClippingResult.LeftOutNone) continue;
                        if (!cr.Inside[cv])
                        {
                            cr.Inside[cv] = true;
                            cr.InsideCount++;
                        }
                        cr.Depth[cv] = Mathf.Max(cr.Depth[cv], -signed[h]);
                        if (cr.Depth[cv] > cr.Deepest) cr.Deepest = cr.Depth[cv];
                    }
                    continue;
                }
                if (i >= _gpu.Owner.Length) continue;
                int k = _gpu.Owner[i];
                int v = i - _gpu.Offset[k];
                ClippingResult r = results[k];
                // Left out on the card: 1 the matching pose, 2 through a front face, 3 cannot be seen (ClippingResult's numbers).
                if (leftOut[h] != ClippingResult.LeftOutNone && r.LeftOut != null)
                {
                    r.LeftOut[v] = leftOut[h];
                    if (leftOut[h] == ClippingResult.LeftOutStill) r.LeftOutStillCount++;
                    else if (leftOut[h] == ClippingResult.LeftOutFront) r.LeftOutFrontCount++;
                    else if (leftOut[h] == ClippingResult.LeftOutHidden) r.LeftOutHiddenCount++;
                    continue;
                }
                if (!r.Inside[v]) r.InsideCount++;
                r.Inside[v] = true;
                r.Depth[v] = Mathf.Max(r.Depth[v], -signed[h]);
                if (r.Depth[v] > r.Deepest) r.Deepest = r.Depth[v];
            }
            // The Current weights' answers: taken from what was kept, or kept for the next Check.
            if (fromKept)
                for (int k = 0; k < _gpu.CurrentSkins; k++)
                {
                    ClippingResult r = results[k];
                    if (!kept.TryGetValue(_gpu.Order[k].Mesh.Renderer, out var was)) continue;
                    for (int j = 0; j < was.Vertex.Length; j++)
                    {
                        int v = was.Vertex[j];
                        if (v < 0 || v >= r.Inside.Length) continue;
                        if (was.Why[j] != ClippingResult.LeftOutNone && r.LeftOut != null)
                        {
                            r.LeftOut[v] = was.Why[j];
                            if (was.Why[j] == ClippingResult.LeftOutStill) r.LeftOutStillCount++;
                            else if (was.Why[j] == ClippingResult.LeftOutFront) r.LeftOutFrontCount++;
                            else if (was.Why[j] == ClippingResult.LeftOutHidden) r.LeftOutHiddenCount++;
                            continue;
                        }
                        r.Inside[v] = true;
                        r.Depth[v] = was.Depth[j];
                        r.InsideCount++;
                        if (r.Depth[v] > r.Deepest) r.Deepest = r.Depth[v];
                    }
                }
            else if (moment != null)
            {
                var keep = new Dictionary<SkinnedMeshRenderer, (int[], byte[], float[])>();
                for (int k = 0; k < _gpu.CurrentSkins; k++)
                {
                    ClippingResult r = results[k];
                    var vs = new List<int>();
                    var why = new List<byte>();
                    var depth = new List<float>();
                    for (int v = 0; v < r.Inside.Length; v++)
                    {
                        byte w = r.LeftOut != null ? r.LeftOut[v] : ClippingResult.LeftOutNone;
                        if (!r.Inside[v] && w == ClippingResult.LeftOutNone) continue;
                        vs.Add(v);
                        why.Add(w);
                        depth.Add(r.Depth[v]);
                    }
                    keep[_gpu.Order[k].Mesh.Renderer] = (vs.ToArray(), why.ToArray(), depth.ToArray());
                }
                _currentKept[moment.Value] = keep;
            }

            // The picture's areas (the dots, Next Clipping), from its CPU bake's positions.
            if (picture)
                for (int k = 0; k < skins; k++)
                {
                    (ViewMesh m, bool gen) = _gpu.Order[k];
                    Vector3[] at = gen ? m.PosGen : m.PosStart;
                    if (at == null || results[k].InsideCount == 0) continue;
                    m.ClipStart ??= new ClippingMesh(at, m.WeldedTriangles, ClipBones(m, m.StartWeights), null, m.Weld);
                    results[k].Areas = ClippingCheck.Areas(m.ClipStart.Edges, at, results[k]);
                }

            // Each mesh's results; a hidden mesh has no clipping.
            foreach (ViewMesh m in _viewMeshes)
            {
                if (m.Weld == null) continue;
                m.ResStart = ClippingResult.None(m.Weld.WeldedCount);
                m.ResGen = m.Gen != null ? ClippingResult.None(m.Weld.WeldedCount) : null;
                m.NextArea = 0;
            }
            for (int k = 0; k < skins; k++)
            {
                (ViewMesh m, bool gen) = _gpu.Order[k];
                if (gen) m.ResGen = results[k];
                else m.ResStart = results[k];
            }
            foreach (ViewMesh m in _viewMeshes)
                if (m.ResGen != null && m.ResStart != null) ClippingCheck.MarkInsideAtZero(m.ResGen, m.ResStart);
            return true;
        }

        /// <summary>Count Clipping Inside Faces: the faces' points' spacing (a face whose longest edge is 2 spacings or less has none).</summary>
        const float FaceSpacing = 0.002f;

        /// <summary>Check Clipping by Joint Turn's moments for <paramref name="test"/>, made once for the animation and the matching pose.</summary>
        JointTurnMoments.Plan PlanKept(TestPose test)
        {
            string key = test.Name + "|" + _sourceRenderer.GetInstanceID() + "|" + _viewSkeletonKey + "|" + TransferPoseName() + "|" +
                         (ViewMode == PositionMode.BakedPose && ViewTransferPose == TransferPose.Scene && _stampNow.TryGetValue("the bones' pose", out string p) ? p : "");
            if (_planKept.TryGetValue(key, out JointTurnMoments.Plan kept)) return kept;
            JointTurnMoments.Plan plan = PlanByTurn(test);
            _planKept[key] = plan;
            return plan;
        }

        void DisposeGpu()
        {
            _gpu?.Dispose();
            _gpu = null;
        }
    }
}
