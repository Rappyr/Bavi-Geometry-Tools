using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// ACTIVE SHAPES FROM THE SCENE, KEPT FOR THE UPLOAD (2.1.0, found while testing the owner's outfits). At upload Modular
    /// Avatar runs first: it sets every outfit's Shape Changers on the avatar's copy as the avatar starts, then removes them.
    /// A group reading the copy would then measure with another outfit's shapes on the body (NEO Panda's while it transfers
    /// onto AgentKrash), and without its own outfit's when that outfit starts off, where the editor (the window, the viewer,
    /// Apply All Groups Now) wears only the outfits the group writes (<see cref="OutfitScope"/>).
    ///
    /// | When | What |
    /// |---|---|
    /// | An upload is asked for, before the SDK copies the avatar (<c>ShapeTransferUploadRequested</c>) | Each group with Active shapes from the scene records what the editor shows now: <see cref="TransferGroup.sceneSource"/>, <see cref="TransferGroup.sceneTargets"/>, and a token this editor session knows |
    /// | The upload builds the group's request (<see cref="ShapeTransferService.BuildAllRequestsFromComponent"/>, build mode) | It uses the record instead of the copy when the token is this session's (the copy carries the record: its target references point at the copy's meshes) |
    /// | Anything else (the editor, a build that was not asked for through the SDK, a record from another session) | The scene, as before |
    /// </summary>
    internal static class ActiveShapesRecord
    {
        const string SessionKey = "BaviGeometry.ShapeTransfer.ActiveShapesRecord";

        /// <summary>Records every Advanced Shape Transfer component in the open scenes (just before an upload copies the avatar).</summary>
        internal static void RecordBeforeTheUploadsCopy()
        {
            foreach (ShapeTransferComponent component in Object.FindObjectsByType<ShapeTransferComponent>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (!EditorUtility.IsPersistent(component)) Record(component);
        }

        /// <summary>Records each group of <paramref name="component"/> that takes its Active shapes from the scene.</summary>
        internal static void Record(ShapeTransferComponent component)
        {
            if (component == null || component.groups == null) return;
            GameObject avatar = AvatarRoots.Of(component.transform);
            string token = Guid.NewGuid().ToString("N");
            bool any = false;
            foreach (TransferGroup g in component.groups)
            {
                if (g == null) continue;
                g.sceneRecord = "";
                g.sceneSource = new HeldShape[0];
                g.sceneTargets = new TargetActiveShape[0];
                if (!g.activeFromScene || g.sourceRenderer == null || avatar == null) continue;
                List<TargetInfo> targets = ShapeTransferService.ResolveGroupTargets(g, avatar);
                // The scene's own rows (the source's on the targets by name are added again at upload, as for a list).
                List<BlendShapeActivation> source = ActiveShapes.SourceFromScene(g.sourceRenderer, targets.ConvertAll(t => t.Renderer), g.shrinkByShape, g.shrinkByName);
                List<TargetShapeActivation> own = ActiveShapes.TargetsFromScene(targets.ConvertAll(t => t.Renderer), g.sourceRenderer, g.shrinkByShape, g.shrinkByName);
                g.sceneSource = source.ConvertAll(a => new HeldShape(a.Name, a.Weight)).ToArray();
                g.sceneTargets = own.ConvertAll(a => new TargetActiveShape(a.Renderer, a.Name, a.Weight)).ToArray();
                g.sceneRecord = token;
                any = true;
            }
            if (any) Remember(token);
        }

        /// <summary>Whether <paramref name="token"/> was recorded in this editor session (an upload asked for now).</summary>
        internal static bool Valid(string token) => !string.IsNullOrEmpty(token) && Array.IndexOf(Tokens(), token) >= 0;

        /// <summary>The group's recorded rows, for a request (null when it has none of that kind).</summary>
        internal static void Rows(TransferGroup group, out List<BlendShapeActivation> source, out List<TargetShapeActivation> targets)
        {
            source = new List<BlendShapeActivation>();
            targets = new List<TargetShapeActivation>();
            if (group.sceneSource != null)
                foreach (HeldShape h in group.sceneSource) if (h != null && !string.IsNullOrEmpty(h.name)) source.Add(new BlendShapeActivation(h.name, h.weight));
            if (group.sceneTargets != null)
                foreach (TargetActiveShape t in group.sceneTargets)
                    if (t != null && t.renderer != null && !string.IsNullOrEmpty(t.name)) targets.Add(new TargetShapeActivation(t.renderer, t.name, t.weight));
        }

        static string[] Tokens()
        {
            string all = SessionState.GetString(SessionKey, "");
            return all.Length == 0 ? new string[0] : all.Split('|');
        }

        static void Remember(string token)
        {
            var list = new List<string>(Tokens()) { token };
            if (list.Count > 32) list.RemoveRange(0, list.Count - 32);   // the last uploads only
            SessionState.SetString(SessionKey, string.Join("|", list));
        }
    }
}
