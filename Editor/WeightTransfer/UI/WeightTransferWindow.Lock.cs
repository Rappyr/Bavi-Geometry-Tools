using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.WeightTransfer
{
    /// <summary>
    /// Matching ▸ Lock (2.1.0, glove-finger build; page 45, idea 1; the owner: "a feature that can Lock/Preserve any vertex
    /// groups/bones you specify"): one row under Unmatched bones, its pull-down holding the groups and the picked bones, and at
    /// its right how many bones of the ticked meshes it keeps (the names in the tooltip), as the second pass's Bone names row
    /// does.
    ///
    ///     Lock              [Fingers + Left wrist         ▾]  31 bones
    ///
    /// | Part | What |
    /// |---|---|
    /// | Pull-down | Fingers, Hands and fingers, Toes, each ticked or not (Hands covers Fingers: Fingers shows ticked and greyed); the picked bones under "Picked bones", each unticked to unlock it; Unlock All |
    /// | Bones card | A "locked" badge on a locked target bone; ⋮ ▸ Lock This Bone's Weights / Unlock This Bone's Weights, or the group that locks it |
    /// | The count | The ticked meshes' bones it keeps, in a slot of fixed width so the pull-down's edge stays put; in the warning colour when the Lock names bones and none is found |
    ///
    /// Not part of a preset, like the mask (<see cref="BoneLock"/>).
    /// </summary>
    public partial class WeightTransferWindow
    {
        static readonly GUIContent LockLabel = new GUIContent("Lock",
            "Keeps the outfit's own weights on chosen bones while the rest of " +
            "each vertex is solved around them; the body's weight on a locked " +
            "bone goes to the bone above it (the hand, for a finger). Fingers, " +
            "Hands and Fingers and Toes come from the source avatar's " +
            "humanoid Animator; single bones from the Bones card (⋮ ▸ Lock This " +
            "Bone's Weights). Useful for glove fingers. Not part of a preset.");

        // The Lock: its groups and its picked bones (the window's own, kept through a script reload; not in a preset).
        // Hands and fingers on by default (2.1.0; the owner, after trying it: "locking hands and fingers should probably be on by
        // default without any downside in most scenarios"). A window saved before with nothing locked takes it once.
        [SerializeField] BoneLock _lock = new BoneLock { Hands = true };
        [SerializeField] bool _lockDefaultApplied;   // set once on the first open; a new window already holds the default

        string _lockFoundKey;
        List<string> _lockFound;

        /// <summary>The Lock row, under Unmatched bones.</summary>
        void DrawLockRow()
        {
            _lock ??= new BoneLock { Hands = true };
            _lock.Bones ??= new List<string>();
            RowCutter row = SettingRows.Row(LockLabel);
            // The count's slot is always there, its width fixed, so the pull-down's edge does not move (a critic).
            Rect countRect = row.Right(BaviGui.Fit(BaviGui.DimMiniStyle, "999 bones", 6f));
            row.Right(4f);
            if (!_lock.IsEmpty)
            {
                List<string> found = LockFound();
                string count = found.Count == 1 ? "1 bone" : $"{found.Count} bones";
                // In the warning colour only when a picked bone is found nowhere: the groups (on by default) find nothing on a
                // skirt or shoes, which is fine.
                bool pickedLost = found.Count == 0 && _lock.Bones.Count > 0;
                GUIStyle style = pickedLost ? BaviGui.Tinted(BaviGui.DimMiniStyle, BaviGui.WarningText) : BaviGui.DimMiniStyle;
                GUI.Label(BaviGui.Middle(countRect, LineHeight), new GUIContent(count, found.Count == 0
                    ? "No bone of the ticked meshes is locked: they have none of these bones (or the source has no humanoid Animator for Fingers, Hands and Toes). Fine for meshes without hands, such as a skirt or shoes."
                    : "Locked bones in the ticked meshes:" + Names(found, 40)), style);
            }
            Rect r = BaviGui.Middle(row.Rest, LineHeight);
            string text = _lock.Describe();
            if (EditorGUI.DropdownButton(r, new GUIContent(BaviGui.Ellipsize(text, EditorStyles.popup, r.width - 16f), LockLabel.tooltip), FocusType.Keyboard, EditorStyles.popup))
                ShowLockMenu(r);
        }

        void ShowLockMenu(Rect under)
        {
            var menu = new GenericMenu();
            bool humanoid = BoneLock.HumanoidAnimator(_sourceRenderer) != null;
            if (!humanoid)
            {
                foreach (string g in new[] { "Fingers", "Hands and Fingers", "Toes" })
                    menu.AddDisabledItem(new GUIContent(g + " (the source has no humanoid Animator)"), false);
            }
            else
            {
                if (_lock.Hands) menu.AddDisabledItem(new GUIContent("Fingers (in Hands and Fingers)"), true);
                else menu.AddItem(new GUIContent("Fingers"), _lock.Fingers, () => { _lock.Fingers = !_lock.Fingers; LockChanged(); });
                menu.AddItem(new GUIContent("Hands and Fingers"), _lock.Hands, () => { _lock.Hands = !_lock.Hands; LockChanged(); });
                menu.AddItem(new GUIContent("Toes"), _lock.Toes, () => { _lock.Toes = !_lock.Toes; LockChanged(); });
            }
            menu.AddSeparator(string.Empty);
            if (_lock.Bones.Count == 0)
                menu.AddDisabledItem(new GUIContent("Picked Bones: Bones card ▸ ⋮ ▸ Lock This Bone's Weights"));
            foreach (string name in _lock.Bones)
            {
                string bone = name;
                menu.AddItem(new GUIContent("Picked Bones/" + MenuSafe(bone)), true, () => { _lock.Bones.Remove(bone); LockChanged(); });
            }
            menu.AddSeparator(string.Empty);
            if (_lock.IsEmpty) menu.AddDisabledItem(new GUIContent("Unlock All"));
            else menu.AddItem(new GUIContent("Unlock All"), false, () => { _lock = new BoneLock(); LockChanged(); });
            menu.DropDown(under);
        }

        void LockChanged()
        {
            _lockFound = null;
            _bonesDirty = true;   // the Bones card's badges
            Repaint();
        }

        /// <summary>Lock or unlock one target bone by name (the Bones card's ⋮).</summary>
        void SetBoneLocked(string name, bool locked)
        {
            if (string.IsNullOrEmpty(name)) return;
            _lock ??= new BoneLock();
            _lock.Bones ??= new List<string>();
            if (locked && !_lock.Bones.Contains(name)) _lock.Bones.Add(name);
            if (!locked) _lock.Bones.Remove(name);
            LockChanged();
        }

        /// <summary>The ticked meshes' bones the Lock keeps, by name, kept until the Lock or the ticked meshes change.</summary>
        List<string> LockFound()
        {
            var key = new System.Text.StringBuilder(JsonUtility.ToJson(_lock));
            key.Append('|').Append(_sourceRenderer != null ? _sourceRenderer.GetInstanceID() : 0);
            foreach (TargetInfo t in _discoveredTargets)
                if (t?.Renderer != null && t.IsEnabled) key.Append('|').Append(t.Renderer.GetInstanceID());
            key.Append('|').Append(_seenBoneSignature);
            if (_lockFound != null && _lockFoundKey == key.ToString()) return _lockFound;
            _lockFoundKey = key.ToString();
            var found = new List<string>();
            Transform[] sourceBones = _sourceRenderer != null ? _sourceRenderer.bones : null;
            foreach (TargetInfo t in _discoveredTargets)
            {
                if (t?.Renderer == null || !t.IsEnabled || sourceBones == null) continue;
                Transform[] bones = t.Renderer.bones;
                if (bones == null) continue;
                BoneMappingResult mapping = BoneMapper.BuildMapping(sourceBones, bones);
                foreach (int b in _lock.Resolve(_sourceRenderer, sourceBones, bones, mapping))
                    if (bones[b] != null && !found.Contains(bones[b].name)) found.Add(bones[b].name);
            }
            return _lockFound = found;
        }

        /// <summary>
        /// The picked target's bones the Lock keeps, and per group (Fingers, Hands and fingers, Toes) the bones that group locks,
        /// for the badges and the ⋮'s words.
        /// </summary>
        HashSet<int> LockedOnPicked(BoneMappingResult mapping, out HashSet<int>[] byGroup)
        {
            byGroup = new[] { new HashSet<int>(), new HashSet<int>(), new HashSet<int>() };
            if (_lock == null || _lock.IsEmpty || _boneTargetTransforms == null) return new HashSet<int>();
            if (_lock.Fingers) byGroup[0] = new BoneLock { Fingers = true }.Resolve(_sourceRenderer, _boneSourceTransforms, _boneTargetTransforms, mapping);
            if (_lock.Hands) byGroup[1] = new BoneLock { Hands = true }.Resolve(_sourceRenderer, _boneSourceTransforms, _boneTargetTransforms, mapping);
            if (_lock.Toes) byGroup[2] = new BoneLock { Toes = true }.Resolve(_sourceRenderer, _boneSourceTransforms, _boneTargetTransforms, mapping);
            return _lock.Resolve(_sourceRenderer, _boneSourceTransforms, _boneTargetTransforms, mapping);
        }

        /// <summary>The group that locks this target bone ("Fingers"), or null when it is only picked or not locked.</summary>
        string LockGroupOf(int targetIndex) =>
            BoneLock.GroupWord(_boneLockedByGroup[0].Contains(targetIndex), _boneLockedByGroup[1].Contains(targetIndex), _boneLockedByGroup[2].Contains(targetIndex));

        static string Names(List<string> names, int most)
        {
            if (names.Count <= most) return string.Join(", ", names);
            return string.Join(", ", names.GetRange(0, most)) + $" and {names.Count - most} more";
        }
    }
}
