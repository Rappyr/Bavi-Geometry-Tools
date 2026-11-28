using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// THE SHAPE TOGGLE SETUP (2.0.97; the owner: "make a VRCFury toggle for blendshapes and transfer for clothing a one
    /// click solution… select the body and the blendshapes they want to transfer… If a Advance Shape Transfer component
    /// exists already on said avatar you add a new group for transfer instead of creating a new gameobject/component").
    /// The usual job: sculpt shapes on the body in the Mesh Editor, let the Advanced Shape Transfer component carry them
    /// onto the outfit at upload, and turn each on and off with a VRCFury toggle that names the shape. One call, one Undo step:
    ///
    /// | Step | What it does | When something is already there |
    /// |---|---|---|
    /// | 1. The component | A new object "Advanced Shape Transfer" under the avatar, with the component | The avatar's component gets the group: never a second component |
    /// | 2. The group | A new group: source the body, all meshes under the avatar, the chosen shapes ticked (× 1), named after them | A shape another group of this body already transfers is left out (transferring it twice would write it twice); with none left, no group is added |
    /// | 3. The toggles | Under "Shape Toggles", an object per shape with a VRCFury toggle: menu "&lt;folder&gt;/&lt;shape&gt;", the shape at 100 on every renderer | A toggle that already sets the shape is kept, not doubled |
    ///
    /// Without VRCFury, steps 1 and 2 are done and the report says the toggles need VRCFury. The avatar is the one the
    /// upload uses (<see cref="AvatarRoots"/>). A shape the body does not have yet (made in a Mesh Editor session not
    /// saved yet) is set up all the same: the transfer and the toggle find it once the edit is saved.
    ///
    /// Where: the Shape Toggle Setup window (<see cref="ShapeToggleSetupWindow"/>), opened pre-filled from the Mesh
    /// Editor's shape ⋮ (through <see cref="ShapeToggleHook"/>), a skinned mesh renderer's ⋮, the component's Groups
    /// heading and the Tools menu. The component's group ⋮ and shape ⋮ make toggles only (<see cref="MakeToggles"/>).
    /// </summary>
    public static class ShapeToggleSetup
    {
        public const string ComponentObjectName = "Advanced Shape Transfer";
        public const string TogglesObjectName = "Shape Toggles";

        /// <summary>How the toggles are made (VRCFury's own choices for a toggle).</summary>
        public sealed class Options
        {
            /// <summary>Make a VRCFury toggle per shape (needs VRCFury).</summary>
            public bool MakeToggles = true;
            /// <summary>The submenu of the avatar's menu the toggles go into; empty for the top of the menu.</summary>
            public string MenuFolder = "Shapes";
            /// <summary>The toggle keeps its state across worlds (VRCFury's Saved). On by default (2.0.100, the owner).</summary>
            public bool Saved = true;
            /// <summary>The toggle starts on (VRCFury's Default On). On by default (2.0.100, the owner).</summary>
            public bool DefaultOn = true;
            /// <summary>
            /// Empty: one toggle per shape, named after it. A name (2.0.100): one toggle with this name that turns every
            /// shape on together.
            /// </summary>
            public string ToggleName = string.Empty;

            /// <summary>The setup makes one named toggle for all the shapes.</summary>
            public bool Named => !string.IsNullOrWhiteSpace(ToggleName);
            /// <summary>A radial slider sets how far the shape goes, 0 to 100, in place of on and off (VRCFury's Slider).</summary>
            public bool Slider;

            public string MenuPath(string shape) =>
                string.IsNullOrWhiteSpace(MenuFolder) ? shape : MenuFolder.Trim().TrimEnd('/') + "/" + shape;
        }

        /// <summary>What one call made and found.</summary>
        public sealed class Result
        {
            public ShapeTransferComponent Component;
            public bool ComponentMade, GroupMade;
            /// <summary>The name of the one toggle made for every shape, or null when each shape got its own.</summary>
            public string ToggleName;
            public string GroupName;
            public readonly List<string> Ticked = new List<string>();
            /// <summary>Shapes another group of this body already transfers, and that group's name.</summary>
            public readonly List<(string shape, string group)> AlreadyTransferred = new List<(string, string)>();
            public readonly List<string> TogglesMade = new List<string>(), TogglesFound = new List<string>();
            public bool VrcFuryMissing;
            /// <summary>The object to select afterwards: the last toggle made or found, else the component.</summary>
            public GameObject Focus;

            /// <summary>One line for the Console and the window's status.</summary>
            public string Line()
            {
                var parts = new List<string>();
                if (GroupMade) parts.Add($"{(ComponentMade ? "made the Advanced Shape Transfer component with" : "added")} the group '{GroupName}' ({Join(Ticked)})");
                if (AlreadyTransferred.Count > 0)
                {
                    var names = new List<string>();
                    foreach (var (shape, group) in AlreadyTransferred) names.Add($"'{shape}' (in '{group}')");
                    parts.Add("already transferred: " + string.Join(", ", names));
                }
                if (TogglesMade.Count > 0)
                    parts.Add(string.IsNullOrEmpty(ToggleName)
                        ? $"made VRCFury {(TogglesMade.Count == 1 ? "toggle" : "toggles")} {Join(TogglesMade)}"
                        : $"made the VRCFury toggle '{ToggleName}' for {Join(TogglesMade)}");
                if (TogglesFound.Count > 0) parts.Add($"{Join(TogglesFound)} already {(TogglesFound.Count == 1 ? "has a toggle" : "have toggles")}");
                if (VrcFuryMissing) parts.Add("VRCFury is not in the project, so no toggle was made");
                if (parts.Count == 0) parts.Add("nothing to do");
                return "[Shape Transfer] Shape toggles: " + string.Join("; ", parts) + ".";
            }

            static string Join(List<string> names) => "'" + string.Join("', '", names) + "'";
        }

        [InitializeOnLoadMethod]
        static void Register()
        {
            ShapeToggleHook.OpenSetup = (body, shapes) => ShapeToggleSetupWindow.Open(body, shapes);
            ShapeToggleHook.VrcFuryInstalled = () => VrcFuryToggles.Available;
        }

        /// <summary>Set up the transfer and the toggles for <paramref name="shapes"/> of <paramref name="body"/> (see the class summary).</summary>
        public static Result SetUp(SkinnedMeshRenderer body, IList<string> shapes, Options options = null, string groupName = null)
        {
            options ??= new Options();
            var result = new Result();
            if (body == null || shapes == null || shapes.Count == 0) return result;
            GameObject avatar = AvatarRoots.Of(body.transform);

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Shape Toggle Setup");
            int undoGroup = Undo.GetCurrentGroup();

            // Step 2's filter first: a shape a group of this body already transfers is not ticked again.
            var fresh = new List<string>();
            foreach (string shape in shapes)
            {
                string group = TransferringGroup(avatar, body, shape);
                if (group != null) result.AlreadyTransferred.Add((shape, group));
                else if (!fresh.Contains(shape)) fresh.Add(shape);
            }

            // Steps 1 and 2: the component and a new group.
            ShapeTransferComponent[] comps = avatar.GetComponentsInChildren<ShapeTransferComponent>(true);
            if (fresh.Count > 0)
            {
                TransferGroup group = GroupFields.NewGroup(0);
                // 2.1.0, eleventh round: the name the window shows (the owner: the group name is essential), else made up.
                group.groupName = string.IsNullOrWhiteSpace(groupName) ? GroupName(body, fresh) : groupName.Trim();
                group.sourceRenderer = body;
                group.targetMode = TargetMode.All;
                var entries = new BlendShapeEntry[fresh.Count];
                for (int i = 0; i < fresh.Count; i++) entries[i] = new BlendShapeEntry { name = fresh[i], multiplier = 1f };
                group.blendShapes = entries;

                ShapeTransferComponent comp;
                if (comps.Length > 0)
                {
                    comp = comps[0];
                    ShapeTransferUpgrade.Apply(comp, recordUndo: true);
                    Undo.RecordObject(comp, "Shape Toggle Setup");
                    // 2.1.0, thirteenth round (the owner): the setup is a window of its own with nothing to copy from, so its group
                    // starts with the defaults, as + Group's does (2.0.99 copied the last group of this body).
                    var list = new List<TransferGroup>(comp.groups ?? new TransferGroup[0]) { group };
                    comp.groups = list.ToArray();
                    PrefabUtility.RecordPrefabInstancePropertyModifications(comp);
                    EditorUtility.SetDirty(comp);
                }
                else
                {
                    var holder = new GameObject(ComponentObjectName);
                    Undo.RegisterCreatedObjectUndo(holder, "Shape Toggle Setup");
                    holder.transform.SetParent(avatar.transform, false);
                    comp = holder.AddComponent<ShapeTransferComponent>();
                    comp.groups = new[] { group };
                    result.ComponentMade = true;
                }
                result.Component = comp;
                result.GroupMade = true;
                result.GroupName = group.groupName;
                result.Ticked.AddRange(fresh);
                result.Focus = comp.gameObject;
            }
            else if (comps.Length > 0)
            {
                result.Component = comps[0];
                result.Focus = comps[0].gameObject;
            }

            // Step 3: the toggles.
            if (options.MakeToggles) Toggles(avatar, shapes, options, result);

            Undo.CollapseUndoOperations(undoGroup);
            return result;
        }

        /// <summary>
        /// Only the VRCFury toggles, for shapes a group already transfers (the component's group ⋮ and shape ⋮). One Undo step.
        /// </summary>
        public static Result MakeToggles(SkinnedMeshRenderer body, IList<string> shapes, Options options = null)
        {
            options ??= new Options();
            var result = new Result();
            if (body == null || shapes == null || shapes.Count == 0) return result;
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Make Shape Toggles");
            int undoGroup = Undo.GetCurrentGroup();
            Toggles(AvatarRoots.Of(body.transform), shapes, options, result);
            Undo.CollapseUndoOperations(undoGroup);
            return result;
        }

        internal static void Toggles(GameObject avatar, IList<string> shapes, Options options, Result result)
        {
            if (!VrcFuryToggles.Available)
            {
                result.VrcFuryMissing = true;
                return;
            }
            GameObject host = null;
            if (options.Named)
            {
                // One toggle, named by the user, for every shape that has none yet (a shape two toggles set would fight).
                var fresh = new List<string>();
                foreach (string shape in shapes)
                {
                    Component found = VrcFuryToggles.Find(avatar, shape);
                    if (found != null) { result.TogglesFound.Add(shape); result.Focus = found.gameObject; }
                    else if (!fresh.Contains(shape)) fresh.Add(shape);
                }
                if (fresh.Count == 0) return;
                // One name for the object and the menu: a '/' would make a submenu in VRCFury (the menu folder is for that).
                string name = options.ToggleName.Trim().Replace('/', '-');
                host = FindOrMakeChild(avatar.transform, TogglesObjectName);
                var named = new GameObject(name);
                Undo.RegisterCreatedObjectUndo(named, "Shape Toggle Setup");
                named.transform.SetParent(host.transform, false);
                if (VrcFuryToggles.Make(named, options.MenuPath(name), fresh, options.Saved, options.DefaultOn, options.Slider) != null)
                {
                    result.TogglesMade.AddRange(fresh);
                    result.ToggleName = name;
                    result.Focus = named;
                }
                return;
            }
            foreach (string shape in shapes)
            {
                Component found = VrcFuryToggles.Find(avatar, shape);
                if (found != null)
                {
                    result.TogglesFound.Add(shape);
                    result.Focus = found.gameObject;
                    continue;
                }
                host ??= FindOrMakeChild(avatar.transform, TogglesObjectName);
                // One object per toggle, named after the shape: deleting it removes the toggle.
                var holder = new GameObject(shape);
                Undo.RegisterCreatedObjectUndo(holder, "Shape Toggle Setup");
                holder.transform.SetParent(host.transform, false);
                if (VrcFuryToggles.Make(holder, options.MenuPath(shape), shape, options.Saved, options.DefaultOn, options.Slider) != null)
                {
                    result.TogglesMade.Add(shape);
                    result.Focus = holder;
                }
            }
        }

        /// <summary>The name of a group of the avatar's components that transfers <paramref name="shape"/> from <paramref name="body"/>, or null.</summary>
        public static string TransferringGroup(GameObject avatar, SkinnedMeshRenderer body, string shape)
        {
            if (avatar == null) return null;
            foreach (ShapeTransferComponent c in avatar.GetComponentsInChildren<ShapeTransferComponent>(true))
            {
                if (c.groups == null) continue;
                foreach (TransferGroup g in c.groups)
                {
                    if (g == null || g.sourceRenderer != body || g.blendShapes == null) continue;
                    foreach (BlendShapeEntry e in g.blendShapes)
                        if (e != null && e.name == shape) return string.IsNullOrEmpty(g.groupName) ? "(unnamed group)" : g.groupName;
                }
            }
            return null;
        }

        /// <summary>Whether a VRCFury toggle on the avatar already sets <paramref name="shape"/>.</summary>
        public static bool HasToggle(GameObject avatar, string shape) => VrcFuryToggles.Find(avatar, shape) != null;

        /// <summary>"Body: Breast_Big", "Body: Breast_Big, Hips_Wide", "Body: Breast_Big and 3 more".</summary>
        internal static string GroupName(SkinnedMeshRenderer body, List<string> shapes)
        {
            string name = body.name + ": ";
            if (shapes.Count <= 2) return name + string.Join(", ", shapes);
            return name + shapes[0] + $" and {shapes.Count - 1} more";
        }

        static GameObject FindOrMakeChild(Transform parent, string name)
        {
            Transform found = parent.Find(name);
            if (found != null) return found.gameObject;
            var go = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(go, "Shape Toggle Setup");
            go.transform.SetParent(parent, false);
            return go;
        }

        /// <summary>Log the result's line, select and ping what it made.</summary>
        public static Result Show(Result result)
        {
            Debug.Log(result.Line());
            if (result.Focus != null)
            {
                Selection.activeGameObject = result.Focus;
                EditorGUIUtility.PingObject(result.Focus);
            }
            return result;
        }

        // ── A skinned mesh renderer's own ⋮ in the Inspector ──

        [MenuItem(BaviMenu.ShapeValuesRoot + "Shape Toggle Setup…")]
        static void FromRenderer(MenuCommand command) => ShapeToggleSetupWindow.Open(command.context as SkinnedMeshRenderer, null);
    }
}
