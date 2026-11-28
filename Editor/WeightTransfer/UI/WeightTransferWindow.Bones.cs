using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.WeightTransfer
{
    /// <summary>
    /// The Bones card: how the source's bones map onto ONE target mesh, the picked one (its name is
    /// clicked in Targets, or chosen at this card's right; until 2.0.90 the window silently used the
    /// first ticked target). The left column is the source bone, the right column the target bone:
    ///
    ///     [All | Missing | Mapped | Unmatched]
    ///     Hips              →  Hips
    ///     Breast_L          →  no target bone · to Chest
    ///     —                 →  Skirt_01               [unmatched]
    ///     Hair_Root         →  Hair_Root              [PhysBone]
    ///
    /// Rows come from <see cref="WeightTransferBoneRows"/>, rebuilt on the layout event when the
    /// source, the picked target or the ticks change; only the bones that carry weight are listed
    /// (<see cref="WeightTransferBoneRows.Weighted"/>, since the twenty-fourth round of 2.1.0).
    /// </summary>
    public partial class WeightTransferWindow
    {
        static readonly GUIContent BonesTitle = new GUIContent("Bones",
            "How the source's bones map onto one target mesh. Left: the source bone. Right: the target bone. " +
            "Click a target's name above, or choose one at the right, to show its bones.");
        static readonly GUIContent[] BoneFilters =
        {
            // 2.1.0, twenty-fourth round: the bones that carry weight only (WeightTransferBoneRows.Weighted).
            new GUIContent("All", "Bones with weights: every source bone used by the source mesh (or whose " +
                "target bone is used by the target mesh), followed by any unmatched target bone " +
                "that has weights or occupies a missing bone's position (\"other name\")."),
            // 2.1.0, twenty-third round (the owner: "create a tab for it within bones"). It took No target bone's place: a source
            // bone the target lacks matters when the source's weights use it (one name for one idea; five tabs were cut at 460 px).
            new GUIContent("Missing", "Source bones missing from this target: their weights " +
                "transfer to the nearest parent bone. Use the row menu on an " +
                "\"other name\" bone to assign the source name. Remapped " +
                "toe bones appear last with a gray badge and no warning."),
            new GUIContent("Mapped", "Source bones with a target bone: the source's weights go to it. Listed when the source mesh's weights use the " +
                "source bone or the target mesh's weights use the target bone."),
            new GUIContent("Unmatched", "Target bones with no matching source bone that are weighted in the target mesh or match " +
                "a missing bone's position (\"other name\"). Controlled by Settings ▸ Unmatched bones."),
        };

        // Folded until opened (2.0.91, the owner: "the average user doesn't know or wouldn't know what to look for, it
        // takes up space"). A new key, so the open state 2.0.90 remembered does not keep it open.
        readonly Fold BonesFold = new Fold("BonesList", false);
        FixedList _boneListWidget;
        FixedList BoneList => _boneListWidget ??= new FixedList(PrefPrefix + "BoneListLimit", 8)
        {
            EmptyText = "No bone of this kind.",
            NoMatchText = "No bone matches the search."
        };

        List<WeightTransferBoneRows.Row> _boneRows = new List<WeightTransferBoneRows.Row>();
        readonly List<int> _boneView = new List<int>();
        int _boneFilter;
        string _bonesReason;
        // The filter buttons with their counts ("Mapped 15"), rebuilt with the rows (2.0.95: the counts were in the header).
        GUIContent[] _boneFilterLabels = BoneFilters;
        Transform[] _boneSourceTransforms, _boneTargetTransforms;
        // The bone name check over every ticked target (2.1.0, twenty-third round: the owner's AgentKrash for Airi named four
        // twist bones differently), and its sentences for the card's warning strip.
        BoneNameCheck.Report _boneCheck;
        List<string> _boneCheckLines;
        // The bones' names and parents when the check last ran (a Hierarchy change runs it again only when they changed).
        int _seenBoneSignature;
        // The picked target's bones Matching ▸ Lock keeps, and those it keeps by a group (Fingers, Hands, Toes).
        HashSet<int> _boneLocked = new HashSet<int>();
        HashSet<int>[] _boneLockedByGroup = { new HashSet<int>(), new HashSet<int>(), new HashSet<int>() };

        static GUIStyle _arrowStyle;
        static GUIStyle ArrowStyle => _arrowStyle ??= new GUIStyle(BaviGui.DimMiniStyle) { alignment = TextAnchor.MiddleCenter };

        /// <summary>The layout event's rebuild of the rows (Sync).</summary>
        void RebuildBones()
        {
            _boneRows = new List<WeightTransferBoneRows.Row>();
            _boneSourceTransforms = _boneTargetTransforms = null;
            _boneLocked = new HashSet<int>();
            _boneLockedByGroup = new[] { new HashSet<int>(), new HashSet<int>(), new HashSet<int>() };
            _boneFilterLabels = BoneFilters;
            _bonesReason = null;
            // The source's weights read once, for the check and the rows (a 440k-vertex mesh costs a few milliseconds).
            int[] sourceUsed = _sourceRenderer != null && _sourceRenderer.sharedMesh != null
                ? BoneNameCheck.WeightedVertexCounts(_sourceRenderer.sharedMesh, CountBones(_sourceRenderer))
                : null;
            RunBoneCheck(sourceUsed);
            if (_sourceRenderer == null) _bonesReason = "Pick a source renderer above.";
            else if (_pickedTarget == null) _bonesReason = _targetRoot == null ? "Pick the target root above." : "No target mesh to show.";
            else
            {
                _boneSourceTransforms = _sourceRenderer.bones ?? new Transform[0];
                _boneTargetTransforms = _pickedTarget.bones ?? new Transform[0];
                BoneMappingResult mapping = BoneMapper.BuildMapping(_boneSourceTransforms, _boneTargetTransforms);
                // Matching ▸ Lock's bones on this target (2.1.0): the "locked" badge and the ⋮'s Lock / Unlock.
                _boneLocked = LockedOnPicked(mapping, out _boneLockedByGroup);
                // The same locked chains the transfer finds (WeightTransferService: PhysBoneDetector.Detect).
                HashSet<int> physBones = _targetRoot != null ? PhysBoneDetector.Detect(_targetRoot, _pickedTarget).LockedBoneIndices : null;
                List<WeightTransferBoneRows.Row> all = WeightTransferBoneRows.FromBones(_boneSourceTransforms, _boneTargetTransforms, mapping, physBones);
                // Only the bones that carry weight (2.1.0, twenty-fourth round; the owner: not "a bunch of irrelevant bones like
                // skirt"): 402 rows for AgentKrash for Airi's Cloth before. The target's bone at a missing bone's place stays.
                int[] targetUsed = _pickedTarget.sharedMesh != null
                    ? BoneNameCheck.WeightedVertexCounts(_pickedTarget.sharedMesh, _boneTargetTransforms.Length)
                    : null;
                _boneRows = WeightTransferBoneRows.Weighted(all, sourceUsed, targetUsed, row => RenamedFrom(row) != null);
                int leftOut = all.Count - _boneRows.Count;
                WeightTransferBoneRows.Counts counts = WeightTransferBoneRows.Count(_boneRows);
                int missing = _boneCheck != null ? _boneCheck.CountFor(_pickedTarget) : 0;
                int[] n = { _boneRows.Count, missing, counts.Mapped, counts.Unmatched };
                _boneFilterLabels = new GUIContent[BoneFilters.Length];
                for (int i = 0; i < BoneFilters.Length; i++)
                    _boneFilterLabels[i] = new GUIContent($"{BoneFilters[i].text} {n[i]}",
                        i == 0 ? BoneFilters[i].tooltip + " " + WeightTransferBoneRows.Summary(counts) + "." + LeftOutText(leftOut) : BoneFilters[i].tooltip);
            }
            RebuildBoneView();
        }

        /// <summary>The All tab's words for the rows left out, or nothing.</summary>
        static string LeftOutText(int leftOut) =>
            leftOut <= 0 ? string.Empty
                : $" Not listed: {leftOut} other {(leftOut == 1 ? "bone" : "bones")} that no vertex of either mesh is weighted to (the rest of the armature): " +
                  "the transfer moves no weight with them.";

        /// <summary>
        /// The source's weighted bones against every ticked target (<see cref="BoneNameCheck"/>), on the layout event with the
        /// rows: the header word, the warning strip, the rows' badges and the run bar's words come from it.
        /// </summary>
        void RunBoneCheck(int[] sourceUsed)
        {
            _boneCheck = null;
            _boneCheckLines = null;
            _seenBoneSignature = BoneSignature();
            if (_sourceRenderer == null || _sourceRenderer.sharedMesh == null) return;
            var ticked = new List<SkinnedMeshRenderer>();
            foreach (TargetInfo t in _discoveredTargets)
                if (t != null && t.Renderer != null && t.IsEnabled) ticked.Add(t.Renderer);
            if (ticked.Count == 0) return;
            _boneCheck = BoneNameCheck.Check(_sourceRenderer, ticked, BoneNameCheck.HumanoidBones(_sourceRenderer),
                feet: BoneNameCheck.Feet(_sourceRenderer), sourceUsed: sourceUsed);
            List<string> lines = BoneNameCheck.Sentences(_boneCheck);
            _boneCheckLines = lines.Count > 0 ? lines : null;
        }

        /// <summary>
        /// The names and parents of the source's bones and the ticked targets' bones, as one number: a rename or a move in the
        /// Hierarchy changes it (the check runs again, and the generation is out of date: a review found Apply still offered
        /// after the bones were renamed as the warning asked).
        /// </summary>
        int BoneSignature()
        {
            unchecked
            {
                int hash = 17;
                void Add(SkinnedMeshRenderer r)
                {
                    Transform[] bones = r != null ? r.bones : null;
                    if (bones == null) return;
                    foreach (Transform b in bones)
                    {
                        hash = hash * 31 + (b != null ? b.name.GetHashCode() : 0);
                        hash = hash * 31 + (b != null && b.parent != null ? b.parent.GetInstanceID() : 0);
                    }
                }
                Add(_sourceRenderer);
                foreach (TargetInfo t in _discoveredTargets)
                    if (t != null && t.Renderer != null && t.IsEnabled) Add(t.Renderer);
                return hash;
            }
        }

        void RebuildBoneView()
        {
            var shown = new List<int>();
            for (int i = 0; i < _boneRows.Count; i++)
            {
                WeightTransferBoneRows.Kind kind = _boneRows[i].Kind;
                bool show = _boneFilter == 0
                            || (_boneFilter == 1 && (FindingFor(_boneRows[i]) != null || RenamedFrom(_boneRows[i]) != null))
                            || (_boneFilter == 2 && kind == WeightTransferBoneRows.Kind.Mapped)
                            || (_boneFilter == 3 && kind == WeightTransferBoneRows.Kind.Unmatched);
                if (show) shown.Add(i);
            }
            // The check's bones first: each bone of another name with its target bone right under it (a review: the pair was
            // four rows apart, in another order), then humanoid bones missing, then the other weighted bones the target lacks,
            // then the toes (twenty-fifth round: usually fine); the rest as they were.
            _boneView.Clear();
            var placed = new HashSet<int>();
            for (int priority = 0; priority < 4; priority++)
                foreach (int i in shown)
                {
                    if (placed.Contains(i)) continue;
                    BoneNameCheck.Finding f = FindingFor(_boneRows[i]);
                    if (f == null || Priority(f) != priority) continue;
                    _boneView.Add(i);
                    placed.Add(i);
                    if (f.Kind != BoneNameCheck.Kind.Renamed) continue;
                    foreach (int j in shown)
                        if (!placed.Contains(j) && _boneRows[j].Kind == WeightTransferBoneRows.Kind.Unmatched && _boneRows[j].TargetName == f.TargetName)
                        {
                            _boneView.Add(j);
                            placed.Add(j);
                        }
                }
            foreach (int i in shown) if (placed.Add(i)) _boneView.Add(i);
        }

        static int Priority(BoneNameCheck.Finding f) =>
            f.Toe ? 3 : f.Kind == BoneNameCheck.Kind.Renamed ? 0 : f.Kind == BoneNameCheck.Kind.MissingHumanoid ? 1 : 2;

        /// <summary>The check's finding for a source row of the picked target, or null.</summary>
        BoneNameCheck.Finding FindingFor(WeightTransferBoneRows.Row row) =>
            _boneCheck != null && _pickedTarget != null && row.Kind == WeightTransferBoneRows.Kind.NoTargetBone
                ? _boneCheck.For(row.SourceIndex, _pickedTarget)
                : null;

        /// <summary>The source bone an unmatched target row of the picked target stands for (the other side of another name), or null.</summary>
        string RenamedFrom(WeightTransferBoneRows.Row row) =>
            _boneCheck != null && _pickedTarget != null && row.Kind == WeightTransferBoneRows.Kind.Unmatched && row.TargetName != null
                ? _boneCheck.RenamedFrom(row.TargetName, _pickedTarget)
                : null;

        void DrawBonesCard()
        {
            // A bone missing: "bones missing" in the header in the warning colour, seen while the card is folded (rule 5); toe bones
            // alone: "toe bones missing" in grey (twenty-fifth round).
            bool problem = _boneCheck != null && _boneCheck.HasProblem;
            bool open = BaviGui.BeginSection(BonesFold.Open, BonesTitle, _boneCheck?.HeaderWord, DrawBonesTargetPullDown, null, problem);
            BonesFold.Open = open;
            if (open)
            {
                // The problems, named, one short strip each (the owner: "we warn the user which bones"; a review: one wall of text
                // before).
                if (_boneCheckLines != null)
                {
                    foreach (string line in _boneCheckLines)
                    {
                        BaviGui.WarningStrip(line);
                        EditorGUILayout.Space(2f);
                    }
                }
                if (_bonesReason != null) DimRow(_bonesReason);
                else
                {
                    Rect r = GUILayoutUtility.GetRect(0f, BaviGui.RowHeight, GUILayout.ExpandWidth(true));
                    int filter = BaviGui.Segments(r, _boneFilter, _boneFilterLabels);
                    if (filter != _boneFilter)
                    {
                        _boneFilter = filter;
                        RebuildBoneView();
                        BoneList.Scroll = Vector2.zero;
                    }
                    EditorGUILayout.Space(2f);
                    BoneList.Searchable = _boneRows.Count > 8;
                    BoneList.Draw(_boneView.Count, MatchesBone, DrawBoneRow);
                }
            }
            BaviGui.EndSection(open);
        }

        bool MatchesBone(int i, string text)
        {
            WeightTransferBoneRows.Row row = _boneRows[_boneView[i]];
            return (row.SourceName != null && row.SourceName.IndexOf(text, System.StringComparison.OrdinalIgnoreCase) >= 0)
                   || (row.TargetName != null && row.TargetName.IndexOf(text, System.StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>The picked target, at the card's right: [Shirt ▾], a menu of every target.</summary>
        void DrawBonesTargetPullDown(ref RowCutter row)
        {
            if (_discoveredTargets.Count == 0) return;
            string name = _pickedTarget != null ? _pickedTarget.name : "Choose a target";
            float width = Mathf.Min(BaviGui.Fit(EditorStyles.miniPullDown, name, 4f), Mathf.Max(60f, row.Width * 0.4f));
            Rect r = BaviGui.Middle(row.Right(width), LineHeight);
            var content = new GUIContent(BaviGui.Ellipsize(name, EditorStyles.miniPullDown, r.width),
                "The target mesh whose bones are shown. Clicking a name in Targets chooses it too.");
            if (!EditorGUI.DropdownButton(r, content, FocusType.Keyboard, EditorStyles.miniPullDown)) return;
            var menu = new GenericMenu();
            var used = new HashSet<string>();
            foreach (TargetInfo t in _discoveredTargets)
            {
                if (t == null || t.Renderer == null) continue;
                SkinnedMeshRenderer renderer = t.Renderer;
                string label = MenuSafe(renderer.name) + (t.IsEnabled ? string.Empty : " (not ticked)");
                if (!used.Add(label)) label += $" ({used.Count})";
                menu.AddItem(new GUIContent(label), renderer == _pickedTarget, () =>
                {
                    PickTarget(renderer);
                    Repaint();
                });
            }
            menu.DropDown(r);
        }

        void DrawBoneRow(Rect r, int viewIndex)
        {
            WeightTransferBoneRows.Row row = _boneRows[_boneView[viewIndex]];
            BaviGui.DrawRowBackground(r, false);
            var cut = new RowCutter(new Rect(r.x + 4f, r.y, r.width - 8f, r.height));
            Rect menu = cut.Right(18f);
            // The check's badges: "missing" on a source bone the target lacks, "other name" on the target's bone at a missing
            // bone's place (under it in the list); in the warning colour, in grey for a toe bone (twenty-fifth round).
            BoneNameCheck.Finding finding = FindingFor(row);
            string from = RenamedFrom(row);
            bool otherName = from != null;
            bool locked = row.TargetIndex >= 0 && _boneLocked.Contains(row.TargetIndex);
            string badge = otherName ? "other name"
                : finding != null ? "missing"
                : locked ? "locked"
                : row.PhysBone ? "PhysBone" : row.Kind == WeightTransferBoneRows.Kind.Unmatched ? "unmatched" : null;
            bool toe = finding != null ? finding.Toe : otherName && _boneCheck.RenamedFinding(row.TargetName, _pickedTarget)?.Toe == true;
            bool badgeWarns = (otherName || finding != null) && !toe;
            // Every row keeps the widest badge's slot, so the arrow and the target column line up whether a row has a badge or
            // not (a critic: the Lock's badges made rows with and without one common in the Mapped tab).
            Rect badgeSlot = cut.Right(BaviGui.PillBadgeWidth("other name"));
            Rect badgeRect = badge != null ? new Rect(badgeSlot.xMax - BaviGui.PillBadgeWidth(badge), badgeSlot.y, BaviGui.PillBadgeWidth(badge), badgeSlot.height) : default;
            float half = Mathf.Max(0f, (cut.Width - 14f - 2f * BaviGui.Gap) * 0.5f);
            Rect left = BaviGui.Middle(cut.Left(half), LineHeight);
            Rect arrow = cut.Left(14f);
            Rect right = BaviGui.Middle(cut.Rest, LineHeight);
            string tip = BoneRowTooltip(row);

            if (row.SourceName != null) BaviGui.FittedLabel(left, row.SourceName, BaviGui.RowNameStyle, tip);
            else BaviGui.FittedLabel(left, "—", BaviGui.DimLabelStyle, tip);
            GUI.Label(arrow, "→", ArrowStyle);
            if (row.Kind == WeightTransferBoneRows.Kind.NoTargetBone)
            {
                // With a badge, where its weights go alone (the badge says why; a review: the words were cut at 460 px).
                string to = finding != null
                    ? (row.ToTargetName != null ? "to " + row.ToTargetName : "shared out")
                    : row.ToTargetName != null ? "no target bone · to " + row.ToTargetName : "no target bone · shared out";
                BaviGui.FittedLabel(right, to, BaviGui.DimMiniStyle, tip);
            }
            else BaviGui.FittedLabel(right, row.TargetName ?? string.Empty, BaviGui.RowNameStyle, tip);

            if (badge != null)
            {
                if (badgeWarns) BaviGui.PillBadge(badgeRect, badge, BaviGui.WarningText);
                else BaviGui.PillBadge(badgeRect, badge);
                GUI.Label(badgeRect, new GUIContent(string.Empty, tip));
            }
            if (BaviGui.RowMenuButton(menu)) ShowBoneMenu(row);
        }

        string BoneRowTooltip(WeightTransferBoneRows.Row row)
        {
            string tip = BoneRowTooltipCore(row);
            if (row.TargetIndex < 0 || !_boneLocked.Contains(row.TargetIndex)) return tip;
            string group = LockGroupOf(row.TargetIndex);
            return tip + $" Locked by Matching ▸ Lock ▸ {group ?? "Picked bones"}: " +
                   $"'{row.TargetName}' keeps the outfit's own weights; the body's weight on it goes to the bone above it.";
        }

        string BoneRowTooltipCore(WeightTransferBoneRows.Row row)
        {
            BoneNameCheck.Finding finding = FindingFor(row);
            if (finding != null)
            {
                string to = finding.GoesTo != null ? $"its weights go to '{finding.GoesTo}', the target bone of its nearest mapped parent" : "its weight is shared out over the other bones at each vertex";
                string used = $" The source's weights use it on {finding.Vertices:N0} vertices." + ToeNote(finding);
                switch (finding.Kind)
                {
                    case BoneNameCheck.Kind.Renamed:
                        return $"Source bone '{row.SourceName}' has no target bone of its name, but the target has '{finding.TargetName}' in its position: " +
                               $"the same bone under another name. The transfer pairs bones by name, so {to}, and '{finding.TargetName}' is unmatched." +
                               used + $" ⋮ ▸ Give the Target Bone the Source's Name renames '{finding.TargetName}' to '{row.SourceName}'; then Generate again.";
                    case BoneNameCheck.Kind.MissingHumanoid:
                        return $"Source bone '{row.SourceName}', a humanoid bone, has no target bone: {to}." + used;
                    default:
                        return $"Source bone '{row.SourceName}' has no target bone: {to}." + used;
                }
            }
            string from = RenamedFrom(row);
            if (from != null)
                return $"Target bone '{row.TargetName}' is in the source's '{from}' position: the same bone under another name. No source bone matches it " +
                       $"by name (unmatched): {UnmatchedEffect()} ⋮ ▸ Give the Target Bone the Source's Name renames it to '{from}'; then Generate again." +
                       ToeNote(_boneCheck.RenamedFinding(row.TargetName, _pickedTarget));
            switch (row.Kind)
            {
                case WeightTransferBoneRows.Kind.Mapped:
                    string how = row.How == WeightTransferBoneRows.Match.SameName ? " (the same name)"
                        : row.How == WeightTransferBoneRows.Match.SuffixStripped ? " (matched after removing a Play Mode suffix such as \" (1)\" or \"$…\")"
                        : " (matched by the last part of the name)";
                    string text = $"Source bone '{row.SourceName}' → target bone '{row.TargetName}'{how}.";
                    return row.PhysBone ? text + " The target bone is in a VRCPhysBone chain: " + UnmatchedEffect() : text;
                case WeightTransferBoneRows.Kind.NoTargetBone:
                    return row.ToTargetName != null
                        ? $"Source bone '{row.SourceName}' has no target bone: its weights go to '{row.ToTargetName}', the target bone of its nearest mapped parent."
                        : $"Source bone '{row.SourceName}' has no target bone and no mapped parent: its weight is shared out over the other bones at each vertex.";
                default:
                    return $"Target bone '{row.TargetName}' has no source bone (unmatched)"
                           + (row.PhysBone ? " and is in a VRCPhysBone chain" : string.Empty) + ": " + UnmatchedEffect();
            }
        }

        /// <summary>For a toe bone (twenty-fifth round): why its badge is grey and it is not warned of; else nothing.</summary>
        static string ToeNote(BoneNameCheck.Finding finding) => finding != null && finding.Toe
            ? $" A toe bone: '{finding.GoesTo}', which gets its weights, is below the avatar's foot too, so " +
              "this part of the toes bends with it. Usually fine, so no warning is shown (its badge is gray)."
            : string.Empty;

        /// <summary>What Settings ▸ Unmatched bones does to a locked bone, as a sentence ending.</summary>
        string UnmatchedEffect() => _settings.PreservedBoneMode switch
        {
            PreservedBoneMode.PreserveUnmatched => "it keeps its weights.",
            PreservedBoneMode.PreserveAllWeights => "it keeps its weights, and a vertex where the kept bones have over 99% of the weight keeps all of its weights.",
            _ => "it is solved like the other bones (Settings ▸ Unmatched bones)."
        };

        void ShowBoneMenu(WeightTransferBoneRows.Row row)
        {
            var menu = new GenericMenu();
            Transform source = Bone(_boneSourceTransforms, row.SourceIndex);
            Transform target = Bone(_boneTargetTransforms, row.TargetIndex);
            // A bone of another name: its target bone, from either row of the pair.
            BoneNameCheck.Finding finding = FindingFor(row);
            string sourceName = finding?.Kind == BoneNameCheck.Kind.Renamed ? row.SourceName : RenamedFrom(row);
            Transform renameTarget = finding?.Kind == BoneNameCheck.Kind.Renamed ? TargetBoneNamed(finding.TargetName) : sourceName != null ? target : null;
            AddSelect(menu, "Select Source Bone", source);
            AddSelect(menu, "Select Target Bone", target ?? renameTarget);
            if (renameTarget != null && sourceName != null)
            {
                // The fix the warning asks for, one bone at a time, undoable (Edit ▸ Undo); the mapping itself is unchanged.
                string to = sourceName;
                Transform bone = renameTarget;
                menu.AddSeparator(string.Empty);
                menu.AddItem(new GUIContent($"Give the Target Bone the Source's Name ({MenuSafe(bone.name)} → {MenuSafe(to)})"), false, () => RenameBone(bone, to));
            }
            // Matching ▸ Lock (2.1.0): one target bone at a time; a bone a group locks says which.
            menu.AddSeparator(string.Empty);
            string lockGroup = target != null ? LockGroupOf(row.TargetIndex) : null;
            bool keptAlready = (row.Kind == WeightTransferBoneRows.Kind.Unmatched || row.PhysBone) && _settings.PreservedBoneMode != PreservedBoneMode.Disabled;
            if (target == null) menu.AddDisabledItem(new GUIContent("Lock This Bone's Weights (no target bone)"));
            else if (lockGroup != null)
                menu.AddDisabledItem(new GUIContent($"Locked by Matching ▸ Lock ▸ {lockGroup}"), true);
            else if (keptAlready && !(_lock?.Bones?.Contains(target.name) ?? false))
                menu.AddDisabledItem(new GUIContent("Lock This Bone's Weights (Unmatched bones ▸ Keep Their Weights keeps them already)"));
            else
            {
                string name = target.name;
                bool picked = _lock != null && _lock.Bones != null && _lock.Bones.Contains(name);
                menu.AddItem(new GUIContent(picked ? "Unlock This Bone's Weights" : "Lock This Bone's Weights"), false, () => SetBoneLocked(name, !picked));
            }
            menu.AddSeparator(string.Empty);
            if (row.SourceName != null)
            {
                string name = row.SourceName;
                menu.AddItem(new GUIContent("Copy Source Bone Name"), false, () => EditorGUIUtility.systemCopyBuffer = name);
            }
            if (row.TargetName != null)
            {
                string name = row.TargetName;
                menu.AddItem(new GUIContent("Copy Target Bone Name"), false, () => EditorGUIUtility.systemCopyBuffer = name);
            }
            menu.ShowAsContext();
        }

        /// <summary>The picked target's bone of this name, or null.</summary>
        Transform TargetBoneNamed(string name)
        {
            if (_boneTargetTransforms == null || name == null) return null;
            foreach (Transform b in _boneTargetTransforms) if (b != null && b.name == name) return b;
            return null;
        }

        /// <summary>Renames <paramref name="bone"/> with Undo, kept on a prefab instance as an override; the check runs again.</summary>
        void RenameBone(Transform bone, string name)
        {
            if (bone == null) return;
            Undo.RecordObject(bone.gameObject, "Give the Target Bone the Source's Name");
            bone.gameObject.name = name;
            if (PrefabUtility.IsPartOfPrefabInstance(bone.gameObject)) PrefabUtility.RecordPrefabInstancePropertyModifications(bone.gameObject);
            _bonesDirty = true;
            Repaint();
        }

        static Transform Bone(Transform[] bones, int index) =>
            bones != null && index >= 0 && index < bones.Length ? bones[index] : null;

        static void AddSelect(GenericMenu menu, string label, Transform bone)
        {
            if (bone == null)
            {
                menu.AddDisabledItem(new GUIContent(label));
                return;
            }
            menu.AddItem(new GUIContent(label), false, () =>
            {
                Selection.activeTransform = bone;
                EditorGUIUtility.PingObject(bone.gameObject);
            });
        }
    }
}
