using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.UI
{
    /// <summary>
    /// The command bar under the tabs: one button that adds a shape, bone group or mask to the
    /// meshes you tick (it follows the view), a ⋮ button beside it with actions on each mesh's
    /// selected item, and Exit and Save… at the right. Every command opens the same form
    /// (MeshBatchPopup), which names the meshes and says which cannot take it. The operations
    /// themselves are MeshBatchCommands.
    /// </summary>
    public partial class MeshEditorWindow
    {
        static readonly GUIContent _newShapeCommand = new GUIContent("+ New Shape…",
            "Add a new empty shape with this name to the ticked meshes and set it as their edit target.");
        static readonly GUIContent _addBoneCommand = new GUIContent("+ Add Bone Group…",
            "Create an empty bone group by name on the ticked meshes for an unweighted bone so it can be painted.");
        static readonly GUIContent _newMaskCommand = new GUIContent("+ New Mask…",
            "Add a new empty mask with this name to the ticked meshes and set it as their tool mask and painted group.");
        static readonly GUIContent _exitContent = new GUIContent("Exit and Save…",
            "Review all unsaved changes, choose which ones to keep, and exit edit mode.");
        static GUIContent _moreCommandsIcon;
        static GUIContent MoreCommandsIcon => _moreCommandsIcon ??= EditorGUIUtility.TrIconContent("_Menu",
            "More actions for the selected item of each mesh");

        static GUIStyle _commandStyle, _commandMoreStyle;
        static GUIStyle CommandStyle => _commandStyle ??= new GUIStyle(GUI.skin.FindStyle("ButtonLeft") ?? EditorStyles.miniButtonLeft)
            { fixedHeight = 0f, margin = new RectOffset(0, 0, 0, 0) };
        static GUIStyle CommandMoreStyle => _commandMoreStyle ??= new GUIStyle(GUI.skin.FindStyle("ButtonRight") ?? EditorStyles.miniButtonRight)
            { fixedHeight = 0f, margin = new RectOffset(0, 0, 0, 0), padding = new RectOffset(2, 2, 2, 2) };

        const float CommandBarHeight = 30f;
        const float CommandHeight = 20f;
        const float MoreWidth = 24f;

        // Where the form opens, from the last repaint; and a form a menu asked for, opened on the
        // next event because a menu callback has no GUI context to anchor it.
        Rect _commandRect;
        MeshBatchPopup.Request _pendingBatch;

        GUIContent AddCommand => _view == WindowView.Bones ? _addBoneCommand
            : _view == WindowView.Masks ? _newMaskCommand : _newShapeCommand;

        void DrawCommandBar(MeshEditorSession session)
        {
            Rect bar = GUILayoutUtility.GetRect(0f, CommandBarHeight, GUILayout.ExpandWidth(true));
            var row = new RowCutter(new Rect(bar.x + 6f, bar.y, bar.width - 12f, bar.height));

            Rect exit = Middle(row.Right(Fit(GUI.skin.button, _exitContent.text, 24f)), CommandHeight);
            // One way out: the review lists every change and chooses save or discard per row.
            if (GUI.Button(exit, _exitContent))
            {
                MeshEditorSession.RequestExit();
                GUIUtility.ExitGUI();
            }

            GUIContent add = AddCommand;
            Rect pair = Middle(row.Left(Fit(CommandStyle, add.text, 12f) + MoreWidth), CommandHeight);
            var addRect = new Rect(pair.x, pair.y, pair.width - MoreWidth, pair.height);
            var moreRect = new Rect(addRect.xMax, pair.y, MoreWidth, pair.height);
            if (Event.current.type == EventType.Repaint) _commandRect = pair;

            if (GUI.Button(addRect, add, CommandStyle))
                PopupWindow.Show(pair, new MeshBatchPopup(session, AddRequest(session), this));
            if (GUI.Button(moreRect, MoreCommandsIcon, CommandMoreStyle))
                ShowMoreCommands(session, moreRect);
        }

        void ShowPendingBatchPopup(MeshEditorSession session)
        {
            if (_pendingBatch == null || Event.current.type != EventType.Layout) return;
            var request = _pendingBatch;
            _pendingBatch = null;
            if (_commandRect.width > 0f) PopupWindow.Show(_commandRect, new MeshBatchPopup(session, request, this));
        }

        void ShowMoreCommands(MeshEditorSession session, Rect under)
        {
            var menu = new GenericMenu();
            MeshBatchPopup.Request request = _view == WindowView.Bones ? ResetBonesRequest(session)
                : _view == WindowView.Masks ? DeleteMasksRequest(session) : RenameShapesRequest(session);
            menu.AddItem(new GUIContent(request.Title + "…"), false, () =>
            {
                if (MeshEditorSession.Instance != session) return;
                _pendingBatch = request;
                Repaint();
            });
            menu.DropDown(under);
        }

        // ── Requests ──

        MeshBatchPopup.Request AddRequest(MeshEditorSession session)
        {
            switch (_view)
            {
                case WindowView.Bones:
                    return new MeshBatchPopup.Request
                    {
                        Title = "Add Bone Group", Confirm = "Add", NameLabel = "Bone",
                        Description = "Lists bones of these meshes that have no weights yet. The group lets you paint the bone.",
                        Choices = MeshBatchCommands.UnboundBoneNames(session), MeshesLabel = "Add to",
                        Check = MeshBatchCommands.CheckNewBoneGroup,
                        // The box gates scene tools, not list commands, so an unticked mesh still
                        // starts ticked here; its row says the box is off.
                        Detail = (owner, name) => owner.Editable ? null : "Edits off",
                        StartsTicked = owner => owner.Renderer is SkinnedMeshRenderer,
                        Apply = MeshBatchCommands.AddBoneGroup,
                    };
                case WindowView.Masks:
                    return new MeshBatchPopup.Request
                    {
                        Title = "New Mask", Confirm = "Create", AsksName = true,
                        InitialName = SuggestName(session, "Mask", (owner, name) => MeshBatchCommands.CheckNewMask(owner, name) == null),
                        Description = "The new mask becomes each mesh's tool mask, so sculpting there reaches only what you paint into it.",
                        MeshesLabel = "Add to",
                        Check = MeshBatchCommands.CheckNewMask,
                        Detail = (owner, name) => owner.Editable ? null : "Edits off",
                        StartsTicked = owner => true,
                        Apply = MeshBatchCommands.AddMask,
                    };
                default:
                    return new MeshBatchPopup.Request
                    {
                        Title = "New Shape", Confirm = "Create", AsksName = true,
                        InitialName = SuggestName(session, "New Shape", (owner, name) => MeshBatchCommands.CheckNewShape(owner, name) == null),
                        MeshesLabel = "Add to",
                        Check = MeshBatchCommands.CheckNewShape,
                        Detail = (owner, name) => owner.Editable ? null : "Edits off",
                        StartsTicked = owner => true,
                        Apply = MeshBatchCommands.AddShape,
                    };
            }
        }

        MeshBatchPopup.Request RenameShapesRequest(MeshEditorSession session)
        {
            // Every mesh with a shape selected starts ticked, whatever that shape is called.
            // Ticking only the meshes whose name matched left a mesh out whenever the names had
            // drifted apart, which is what the entry shape used to do.
            return new MeshBatchPopup.Request
            {
                Title = "Rename Selected Shapes", Confirm = "Rename", AsksName = true, NameLabel = "New name",
                // Empty on purpose: every mesh with a shape selected is ticked, so a pre-filled
                // name plus one Enter would rename the other meshes' shapes to it. Each row shows
                // the name it has now.
                InitialName = string.Empty,
                Description = "Renames the edit target of each ticked mesh. Unsaved sculpting stays with the shape.",
                MeshesLabel = "Rename on",
                Check = MeshBatchCommands.CheckRenameShape,
                // The current name; the new one is in the field above.
                Detail = (owner, name) => MeshBatchCommands.SelectedShapeName(owner),
                StartsTicked = owner => MeshBatchCommands.SelectedShapeName(owner) != null,
                Unchanged = MeshBatchCommands.RenameKeepsName,
                Apply = MeshBatchCommands.RenameSelectedShapes,
            };
        }

        MeshBatchPopup.Request DeleteMasksRequest(MeshEditorSession session)
        {
            string focused = SelectedMaskName(session.EditSet.Owners[session.FocusedOwnerId]);
            return new MeshBatchPopup.Request
            {
                Title = "Delete Selected Masks", Confirm = "Delete",
                Description = "Deletes the highlighted mask of each ticked mesh. It is removed when you save; until then Exit and Save… lists it and can keep it.",
                MeshesLabel = "Delete from",
                Check = MeshBatchCommands.CheckDeleteMask,
                Detail = (owner, name) => SelectedMaskName(owner),
                StartsTicked = owner => focused != null && SelectedMaskName(owner) == focused,
                Apply = (s, ids, name) => MeshBatchCommands.DeleteSelectedMasks(s, ids),
            };
        }

        static MeshBatchPopup.Request ResetBonesRequest(MeshEditorSession session) => new MeshBatchPopup.Request
        {
            Title = "Reset Bone Weights", Confirm = "Reset",
            Description = "Replaces the bone weights of each ticked mesh with those of its source mesh, including any you painted. One undo step.",
            MeshesLabel = "Reset",
            Check = MeshBatchCommands.CheckResetBones,
            StartsTicked = owner => false,
            Apply = (s, ids, name) => MeshBatchCommands.ResetBoneWeights(s, ids),
        };

        static string SelectedMaskName(MeshEditOwner owner)
        {
            int index = MeshBatchCommands.SelectedMaskIndex(owner);
            return index < 0 ? null : owner.Groups.Groups[index].Name;
        }

        /// <summary>The base name, or the first "base N" that every mesh accepts.</summary>
        internal static string SuggestName(MeshEditorSession session, string baseName, System.Func<MeshEditOwner, string, bool> free)
        {
            for (int n = 0; n < 1000; n++)
            {
                string candidate = n == 0 ? baseName : $"{baseName} {n}";
                bool ok = true;
                foreach (var owner in session.EditSet.Owners)
                    if (!free(owner, candidate)) { ok = false; break; }
                if (ok) return candidate;
            }
            return baseName;
        }
    }
}
