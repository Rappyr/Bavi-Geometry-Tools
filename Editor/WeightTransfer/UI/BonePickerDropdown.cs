using System;
using System.Collections.Generic;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace BaviGeometry.WeightTransfer
{
    /// <summary>
    /// THE WEIGHTS VIEW'S BONE LIST (2.1.0, fifteenth round; the owner: the bone menu "is just too small"): Unity's search
    /// dropdown, tall, with a search field, the bones with weight on a mesh shown in the order the viewer steps through them
    /// (the source's armature from the hips down), then groups for the clothing's own bones and the bones only the source
    /// has weight on. Its state is the window's, so it opens where it was.
    /// </summary>
    internal sealed class BonePickerDropdown : AdvancedDropdown
    {
        readonly IReadOnlyList<string> _bones;
        readonly IReadOnlyList<string> _ownBones;
        readonly IReadOnlyList<string> _sourceOnly;
        readonly string _current;
        readonly Action<string> _picked;

        public BonePickerDropdown(AdvancedDropdownState state, IReadOnlyList<string> bones, IReadOnlyList<string> ownBones,
            IReadOnlyList<string> sourceOnly, string current, Action<string> picked)
            : base(state)
        {
            _bones = bones;
            _ownBones = ownBones;
            _sourceOnly = sourceOnly;
            _current = current;
            _picked = picked;
            minimumSize = new Vector2(280f, 440f);
        }

        protected override AdvancedDropdownItem BuildRoot()
        {
            var root = new AdvancedDropdownItem("Bones with weight");
            foreach (string b in _bones) root.AddChild(Item(b));
            if (_ownBones != null && _ownBones.Count > 0)
            {
                var own = new AdvancedDropdownItem("The clothing's own bones");
                foreach (string b in _ownBones) own.AddChild(Item(b));
                root.AddChild(own);
            }
            if (_sourceOnly != null && _sourceOnly.Count > 0)
            {
                var only = new AdvancedDropdownItem("Only on the source");
                foreach (string b in _sourceOnly) only.AddChild(Item(b));
                root.AddChild(only);
            }
            return root;
        }

        AdvancedDropdownItem Item(string bone) => new BoneItem(bone == _current ? bone + "   ●" : bone, bone);

        protected override void ItemSelected(AdvancedDropdownItem item)
        {
            if (item is BoneItem b) _picked?.Invoke(b.Bone);
        }

        sealed class BoneItem : AdvancedDropdownItem
        {
            public readonly string Bone;
            public BoneItem(string label, string bone) : base(label) { Bone = bone; }
        }
    }
}
