using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// A blendshape at a weight (0 to 100). 2.1.0: a transfer's source shapes held while the targets are measured against
    /// the source (Advanced Shape Transfer's <c>TransferRequest.SourceShapesHeld</c>, Weight Transfer's
    /// <c>WeightTransferRequest.SourceBlendShapes</c>; the shared box, <see cref="ActiveShapesBox"/>).
    /// </summary>
    [System.Serializable]
    public class BlendShapeActivation
    {
        public string Name;
        public float Weight = 100f;

        public BlendShapeActivation() { }
        public BlendShapeActivation(string name, float weight)
        {
            Name = name;
            Weight = weight;
        }

        /// <summary>
        /// The shapes of <paramref name="held"/> that change <paramref name="mesh"/>: on it, weight not 0, each name once (the
        /// last weight wins), in the list's order. Null when none does. <paramref name="missing"/> receives the names the mesh
        /// does not have.
        /// </summary>
        public static List<BlendShapeActivation> Active(Mesh mesh, IReadOnlyList<BlendShapeActivation> held, List<string> missing = null)
        {
            if (mesh == null || held == null || held.Count == 0) return null;
            var byName = new Dictionary<string, float>();
            var order = new List<string>();
            foreach (BlendShapeActivation a in held)
            {
                if (a == null || string.IsNullOrEmpty(a.Name)) continue;
                if (mesh.GetBlendShapeIndex(a.Name) < 0)
                {
                    if (missing != null && !missing.Contains(a.Name)) missing.Add(a.Name);
                    continue;
                }
                if (!byName.ContainsKey(a.Name)) order.Add(a.Name);
                // 0 to 100, the box's range: every reader (matching, Correct penetration, the viewer) sees the same weight.
                byName[a.Name] = Mathf.Clamp(a.Weight, 0f, 100f);
            }
            var active = new List<BlendShapeActivation>();
            foreach (string name in order)
                if (byName[name] != 0f) active.Add(new BlendShapeActivation(name, byName[name]));
            return active.Count > 0 ? active : null;
        }

        /// <summary>
        /// As <see cref="Active"/>, but a shape held at 0 is kept: for a bake, where 0 overrides the weight the renderer's
        /// Inspector sets (Weight Transfer's Baked Pose). Null when the list names nothing on the mesh.
        /// </summary>
        public static List<BlendShapeActivation> Listed(Mesh mesh, IReadOnlyList<BlendShapeActivation> held, List<string> missing = null)
        {
            if (mesh == null || held == null || held.Count == 0) return null;
            var byName = new Dictionary<string, float>();
            var order = new List<string>();
            foreach (BlendShapeActivation a in held)
            {
                if (a == null || string.IsNullOrEmpty(a.Name)) continue;
                if (mesh.GetBlendShapeIndex(a.Name) < 0)
                {
                    if (missing != null && !missing.Contains(a.Name)) missing.Add(a.Name);
                    continue;
                }
                if (!byName.ContainsKey(a.Name)) order.Add(a.Name);
                byName[a.Name] = Mathf.Clamp(a.Weight, 0f, 100f);
            }
            var listed = new List<BlendShapeActivation>();
            foreach (string name in order) listed.Add(new BlendShapeActivation(name, byName[name]));
            return listed.Count > 0 ? listed : null;
        }
    }
}
