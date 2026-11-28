namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// What <see cref="MeshEditorSession.ApplyTopology"/> did: applied (and the session it started),
    /// or refused or failed with the reason in plain words. Either way the user is where the result
    /// says: a refusal or a failure changed nothing.
    /// </summary>
    internal sealed class TopologyEditResult
    {
        public bool Applied;
        /// <summary>Why nothing happened, in the words the status line shows; null when applied.</summary>
        public string Reason;
        /// <summary>The session the operation started, now the running one; null when not applied.</summary>
        public MeshEditorSession Session;
        /// <summary>The status and run-log line ("Deleted 1,204 faces and 640 vertices on Shirt · 0.62 s").</summary>
        public string Status;
        public double Milliseconds;
        /// <summary>Where the time went, step by step (capture, build, carry, suspend, set, start, stack), for the run log and the benchmarks.</summary>
        public System.Collections.Generic.Dictionary<string, double> Steps = new System.Collections.Generic.Dictionary<string, double>();

        internal static TopologyEditResult Refused(string reason) => new TopologyEditResult { Reason = reason };
    }
}
