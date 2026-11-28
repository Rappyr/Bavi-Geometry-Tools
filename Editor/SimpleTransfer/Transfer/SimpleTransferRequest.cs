using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>Everything one transfer needs. The window fills it; the run log lists its fields.</summary>
    public sealed class SimpleTransferRequest
    {
        public Mesh SourceMesh;
        public Mesh TargetMesh;
        /// <summary>Renderer to point at the new file. Null writes the file only.</summary>
        public Renderer TargetRenderer;

        public MatchMesh Source;
        public MatchMesh Target;
        public Correspondence Map;
        public MatchSettings Settings;
        public int DecisionCount;

        /// <summary>Source shape indices, in source order.</summary>
        public List<int> ShapeIndices = new List<int>();
        /// <summary>Drop every shape the target has before adding the transferred ones.</summary>
        public bool ClearExistingShapes;
        /// <summary>Multiplies the position deltas.</summary>
        public float DeltaScale = 1f;
        /// <summary>Also multiply by the size ratio the alignment found (target size / source size).</summary>
        public bool UseFittedScale;
        /// <summary>Turn the deltas by the rotation the alignment found.</summary>
        public bool TurnWithAlignment = true;
        /// <summary>Add a shape that moves each matched target vertex onto its source point.</summary>
        public bool AddBasisDifference;
        public string BasisDifferenceName = "BasisDifference";
        /// <summary>Folder for the new file. Null or empty: next to the target mesh.</summary>
        public string OutputFolder;

        /// <summary>Fitted turns this close to a right angle are taken as that right angle.</summary>
        public const float RightAngleSnapDegrees = 15f;

        /// <summary>
        /// How the deltas are turned: the alignment's rotation, snapped to the nearest right angle
        /// when it is close to one (so a refit, which leaves a small made-up turn, turns nothing).
        /// </summary>
        public Quaternion DeltaRotation =>
            TurnWithAlignment && Map != null
                ? SimilarityTransform.SnapToRightAngle(Quaternion.Inverse(Map.Alignment.Rotation), RightAngleSnapDegrees)
                : Quaternion.identity;

        public float EffectiveDeltaScale =>
            DeltaScale * (UseFittedScale && Map != null && Map.Alignment.Scale > 0f ? 1f / Map.Alignment.Scale : 1f);
    }
}
