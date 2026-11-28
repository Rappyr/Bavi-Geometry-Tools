using System.Collections.Generic;

namespace BaviGeometry.Common
{
    /// <summary>
    /// WHAT EACH TOOL IS FOR, IN ONE PLACE (2.0.103, the owner: "the difference between 'Simple' and 'Advanced' shape
    /// transfer isn't going to be intuitive for people that are absolutely ignorant"). Written from the owner's own
    /// descriptions of 2026-11-06 and checked against the windows' control names. The same text is shown three ways:
    ///
    /// | Where | How |
    /// |---|---|
    /// | A window's "?" (title bar; the component's master bar) | <see cref="HelpCard"/> as a pop-up |
    /// | A window's first open | <see cref="HelpCard.FirstOpen"/>: a card at the top until "Got it" |
    /// | The Guide (<see cref="GuideWindow"/>) | <see cref="Topics"/>, each opening its documentation page, and every tool's card |
    ///
    /// 2026-11-27, the owner: the question tree (one question a step, 2.0.104 to 2026-11-21) is retired; the Guide points
    /// to the documentation, which has its own Start Here table. The paragraphs below are its history.
    ///
    /// Each line is one sentence. "Watch out" holds only the owner's own cautions. The guide's answers name what the
    /// reader sees on their avatar ("Clothing does not follow the body's blendshapes"), not a tool (2.0.104, the owner
    /// chose guided steps for their compactness, with the indexed layout's plainer goals).
    ///
    /// 2026-11-20, the Guide review (`_guide-review/guide-review.md`; the owner: "too shallow in explanation or lacking in
    /// general", implemented as the review recommends): the Guide is a router and a quick start, and the depth is in the
    /// documentation, one page a tool (<see cref="HelpCard.Content.DocPage"/>, "Documentation…" on every card). Two
    /// levels of questions at most ("Where do you start?" removed: its first answer was given); an answer for refitting
    /// an outfit made for another avatar, which this package does not do; what a good result looks like, how to go back,
    /// what is needed first, and the tools' own words in the Words box.
    /// </summary>
    public static class ToolGuides
    {
        /// <summary>
        /// Simple Shape Transfer's tutorial (<see cref="Tutorial"/>, the owner, 2026-11-21: "let's try the other
        /// transfers"); above the card, which takes it. "check" has Next in its bubble.
        /// </summary>
        public static readonly Tutorial.Step[] SimpleShapeTransferTutorial =
        {
            new Tutorial.Step("source", "Source", "Drop the mesh that has the blendshapes into Source: a renderer, a mesh asset or a model file."),
            new Tutorial.Step("target", "Target", "Drop the mesh that needs them into Target, such as the new version of the same mesh."),
            new Tutorial.Step("shapes", "Shapes", "Tick the blendshapes to copy, or All."),
            new Tutorial.Step("generate", "Generate", "Click Generate. Nothing is written yet: the target shows the result in the Viewer."),
            new Tutorial.Step("check", "Check the Viewer", "Pick a shape in the Viewer and drag its weight: the target should move like the source. Where a piece matched wrong, use Fix by hand, then Generate again."),
            new Tutorial.Step("apply", "Apply", "Click Apply…: it lists what it writes, and Write File writes the new mesh file. Ctrl+Z right after undoes it."),
        };

        public static readonly HelpCard.Content SimpleShapeTransfer = new HelpCard.Content
        {
            Id = "simple-shape-transfer",
            Title = "Simple Shape Transfer",
            Summary = "Copies blendshapes between two nearly identical versions of the same mesh (such as a re-exported or slightly edited mesh). For body-to-clothing transfers, use Advanced Shape Transfer.",
            Steps = new[]
            {
                "Drop the mesh with the blendshapes into Source.",
                "Drop the mesh that needs them into Target.",
                "Tick the blendshapes to copy in Shapes.",
                "Click Generate, then preview each shape in the Viewer.",
                "(Optional) If a piece matched wrong, use Fix by hand inside the Viewer and click Generate again.",
                "Click Apply…, review the changes, and click Write File.",
            },
            Tips = new[]
            {
                "The source mesh is never modified.",
                "Press Ctrl+Z right after Write File to undo, or click Restore… to switch back to the model file's mesh.",
            },
            DocPage = "Documentation~/simple-shape-transfer.md",
            TutorialSteps = SimpleShapeTransferTutorial,
        };

        /// <summary>
        /// Advanced Shape Transfer's tutorial (<see cref="Tutorial"/>, the owner, 2026-11-21; above the card,
        /// which takes it: static fields are set in the order they are written): the card's steps, one field
        /// each. The window knows each id: what it outlines and when it is done ("active" and "check" have Next in their
        /// bubble). The owner (2026-11-21): no step for ticking the meshes (they start ticked; a mesh that should not
        /// change shows in the Viewer), and Active Shapes says what to check and how to fix it, with Auto and Manual.
        /// </summary>
        public static readonly Tutorial.Step[] AdvancedShapeTransferTutorial =
        {
            new Tutorial.Step("source", "Source renderer", "Pick the body as the Source renderer: drag it from the Hierarchy, or click the circle at the right of the field."),
            new Tutorial.Step("root", "Target root", "Pick the outfit's own root object as the Target root. Its meshes are listed under it, all ticked."),
            new Tutorial.Step("active", "Active Shapes", "Make sure the active shapes match what the outfit was made for, such as Heels at 100. If not, switch to Manual and tick them, so the body lines up with the clothing in the Viewer."),
            new Tutorial.Step("shapes", "Shapes to Transfer", "Tick the blendshapes to copy onto the clothing, such as Belly."),
            new Tutorial.Step("generate", "Generate", "Click Generate. Nothing is written yet: the result shows in the Viewer."),
            new Tutorial.Step("check", "Check the Viewer", "Weight 100 and View: Clipping are on: no colored spots means no clipping. Drag the Weight slider to see the shape move."),
            new Tutorial.Step("apply", "Apply or Copy to Component", "Apply writes new mesh files. Copy to Component… instead runs the transfer at every upload, without writing files."),
        };

        public static readonly HelpCard.Content AdvancedShapeTransfer = new HelpCard.Content
        {
            Id = "advanced-shape-transfer",
            Title = "Advanced Shape Transfer",
            Summary = "Copies body blendshapes (such as Belly) onto clothing that already fits. For two versions of the same mesh, use Simple Shape Transfer.",
            Steps = new[]
            {
                "Pick the body as the Source renderer.",
                "Pick the outfit's root object as the Target root, then tick the meshes to update.",
                "Make sure the active shapes match what the outfit was made for, such as Heels at 100. If not, switch Active Shapes to Manual and tick them.",
                "Tick the blendshapes to copy in Shapes to Transfer and click Generate.",
                "Check the Viewer (Weight 100 and View: Clipping are active by default; no colored spots means no clipping).",
                "Click Apply to write new mesh files (for editing further in the Mesh Editor), or Copy to Component… to transfer automatically on upload.",
            },
            Tips = new[]
            {
                "Smoothing (under Settings) can affect clipping on deformed body areas or layered clothing.",
            },
            DocPage = "Documentation~/advanced-shape-transfer.md",
            TutorialSteps = AdvancedShapeTransferTutorial,
        };

        /// <summary>
        /// The component's tutorial (<see cref="Tutorial"/>, the owner, 2026-11-21: "add a walk-through to the component but
        /// introduce the 'Preview' or 'Viewer' workflow into it … it's important that they are aware of their options"): the
        /// component's own route, with Preview as an optional step that names the window's (Copy to Component… brings its
        /// changes back); Revert and Restore are left out (the owner: self-explanatory). Above the card, which takes it.
        /// The owner, later the same day: no "Add a Group" step (a new component has its group already, and it cannot be
        /// removed), and the targets are dropped in (a new group's targets are Chosen Meshes, empty). "active" and "preview"
        /// have Next; the last step has a bubble under Run at Build, which names Apply All Groups Now at the bottom (hidden
        /// under an open group), and one under Apply All Groups Now (<see cref="ComponentRunAtBuildNote"/>,
        /// <see cref="ComponentApplyNote"/>).
        /// </summary>
        public static readonly Tutorial.Step[] ShapeTransferComponentTutorial =
        {
            new Tutorial.Step("source", "Source renderer", "Pick the body as this group's Source renderer."),
            new Tutorial.Step("targets", "Target meshes", "Drop the outfit's meshes into the outlined row, or use its Pick… button. One group per outfit: each outfit can need its own Active Shapes."),
            new Tutorial.Step("active", "Active Shapes", "Make sure the active shapes match what the outfit was made for, such as Heels at 100. If not, switch to Manual and tick them."),
            new Tutorial.Step("shapes", "Shapes to Transfer", "Tick the blendshapes this group transfers, such as Belly."),
            new Tutorial.Step("preview", "Preview (optional)", "Optional: Preview opens this group in the Advanced Shape Transfer window, where Generate shows the result in its Viewer. To keep changes made there, use Copy to Component… and Replace a Group."),
            new Tutorial.Step("build", "Run at Build or Apply", "Run at Build transfers every group at each upload or Build & Test, without writing mesh files. Apply All Groups Now writes mesh files now instead."),
        };

        /// <summary>The last step's bubble under the Run at Build bar.</summary>
        public const string ComponentRunAtBuildNote = "With Run at Build on, every group transfers at each upload or Build & Test, without writing mesh files. To write them now instead, use Apply All Groups Now at the bottom.";
        /// <summary>The last step's bubble under Apply All Groups Now.</summary>
        public const string ComponentApplyNote = "Or click Apply All Groups Now to write mesh files now, as the window's Apply does.";

        public static readonly HelpCard.Content ShapeTransferComponent = new HelpCard.Content
        {
            Id = "shape-transfer-component",
            Title = "Advanced Shape Transfer (Component)",
            Summary = "Automatically transfers body blendshapes on every upload or Build & Test without changing your project's mesh files.",
            Steps = new[]
            {
                "Set Source renderer to the body.",
                "Under Targets, drop the outfit's meshes into Add meshes, or use its Pick… button (one group per outfit).",
                "Tick the blendshapes in Shapes to Transfer and keep Run at Build On (with the component header ticked).",
                "(Optional) Click Preview on a group to test it in the window, or + Group for another outfit.",
                "Upload as usual (requires the VRChat Avatars SDK).",
            },
            Tips = new[]
            {
                "The easiest setup is starting in the Advanced Shape Transfer window and clicking Copy to Component….",
            },
            DocPage = "Documentation~/advanced-shape-transfer.md",
            TutorialSteps = ShapeTransferComponentTutorial,
        };

        public static readonly HelpCard.Content MeshEditor = new HelpCard.Content
        {
            Id = "mesh-editor",
            Title = "Mesh Editor",
            Summary = "Edits meshes directly in the Scene view: sculpt with Grab or Elastic Grab, paint weights, edit blendshapes, or delete, separate, and join parts.",
            Steps = new[]
            {
                "Select the mesh objects in the Hierarchy, then press Tab in the Scene view (or click Edit Hierarchy Selection in the Mesh Editor window).",
                "Pick a brush or tool (click Help at the bottom right of the Scene view for all shortcuts).",
                "Use Grab (1) or Elastic Grab (2) to push clipping spots outward over the body.",
                "Press Tab again to review your edits and save new mesh files.",
            },
            Tips = new[]
            {
                "Entering Play Mode ends the session and discards unsaved edits.",
                "Pressing Delete opens the mesh-element delete menu (vertices, edges, or faces) instead of deleting the object.",
            },
            DocPage = "Documentation~/mesh-editor.md",
        };

        /// <summary>
        /// Weight Transfer's tutorial (<see cref="Tutorial"/>, the owner, 2026-11-21); above the card, which takes it.
        /// "active", "preset" and "check" have Next in their bubble. No step for the meshes: they start ticked, and the
        /// Target root's bubble says to untick the ones that already bend right.
        /// </summary>
        public static readonly Tutorial.Step[] WeightTransferTutorial =
        {
            new Tutorial.Step("source", "Source renderer", "Pick the body as the Source renderer: its bone weights are what is copied."),
            new Tutorial.Step("root", "Target root", "Pick the outfit's own root object as the Target root. Its meshes are listed under it, all ticked: untick any that already bend right."),
            new Tutorial.Step("active", "Active Shapes", "Make sure the active shapes match what the outfit was made for, such as Heels at 100. If not, switch to Manual and tick them."),
            new Tutorial.Step("preset", "Preset", "Pick a Preset: Default for most clothing, Smoother or Smoothest for loose clothing, Skin-Tight for clothing on the skin."),
            new Tutorial.Step("generate", "Generate", "Click Generate. Nothing is written yet: the Viewer shows the new weights."),
            new Tutorial.Step("check", "Check the Viewer", "Pick Full range of motion under Animation, then click Check Clipping: it stops where the clothing clips most. Check breasts, the pelvis and trousers."),
            new Tutorial.Step("apply", "Apply", "Click Apply to write new mesh files. For small fixes to the weights afterwards, use the Mesh Editor's weight painting."),
        };

        public static readonly HelpCard.Content WeightTransfer = new HelpCard.Content
        {
            Id = "weight-transfer",
            Title = "Weight Transfer",
            Summary = "Copies bone weights from the body onto clothing so both bend together.",
            Steps = new[]
            {
                "Pick the body as the Source renderer.",
                "Pick the outfit's root object as the Target root, then tick only the meshes that bend wrong.",
                "(Optional) Pick a Mask painted in the Mesh Editor to limit which vertices change.",
                "Choose a Preset beside Settings (Default for most clothing, Skin-Tight for bodysuits, Smoother/Smoothest for loose outfits).",
                "Click Generate, pick a looping test like Full range of motion under Animation, switch View to Clipping, and click Check Clipping.",
                // The owner (2026-11-21): "small leftovers" read wrong; say it plainly.
                "Click Apply to save new mesh files. For small fixes to the weights, use the Mesh Editor's weight painting.",
            },
            Warnings = new[]
            {
                "Not for refitting clothing to another body, or layers that are too close together (push the outer layer out in the Mesh Editor instead).",
                // The owner (2026-11-21): bending wrong is easily mixed up with clothing not attached to the armature.
                "Clothing that does not move at all is not attached to the avatar's armature yet.",
            },
            Tips = new[]
            {
                "Transfer only the meshes or Mask area needed, and check breasts, pelvis, and trousers in the Viewer.",
                "Unmatched bones (such as PhysBone skirts or hair) keep their original weights unsmoothed.",
            },
            Advanced = true,   // 2.1.0, the owner: for advanced users, to use with care (it was Experimental)
            DocPage = "Documentation~/weight-transfer.md",
            TutorialSteps = WeightTransferTutorial,
        };

        public static readonly HelpCard.Content ExportToBlender = new HelpCard.Content
        {
            Id = "export-to-blender",
            Title = "Export to Blender",
            Summary = "Exports skinned meshes, blendshapes, and bone weights to a .json and .bin pair for the Bavi Blender add-on.",
            Steps = new[]
            {
                "Pick the Root (the avatar or outfit).",
                "Tick the meshes and data channels to export.",
                "Click Export JSON… and keep the .json and .bin files in the same folder.",
                "In Blender, install bavi_blender_import.py from the package's BlenderAddon folder, then import the .json file.",
            },
            Tips = new[]
            {
                "Requires Blender 4.2 or newer.",
                "Only slider values can return to Unity; each blendshape exports only its final frame.",
            },
            Experimental = true,
            DocPage = "Documentation~/into-blender.md",
        };

        // ── The Guide's topics (2026-11-27) ──

        /// <summary>
        /// One row of the Guide: what the reader sees on their avatar or wants done, one line that says it more exactly, and
        /// the documentation page it opens. The owner (2026-11-27): "make the guide point to the documentation instead since we
        /// are retiring the old guide questionnaire". The rows follow the documentation's own Start Here table
        /// (<c>Documentation~/README.md</c>), so the Guide and the documentation route the same way.
        /// </summary>
        public sealed class Topic
        {
            /// <summary>Bold on the row: 52 characters or fewer.</summary>
            public string Title;
            /// <summary>The line under it: one sentence.</summary>
            public string Line;
            /// <summary>The page it opens, from the repository's root, as <see cref="HelpCard.Content.DocPage"/>.</summary>
            public string Page;
            /// <summary>The page's own title, shown as where the row leads.</summary>
            public string PageTitle;

            /// <summary>The page as a card, for <see cref="HelpCard.OpenDocs"/>.</summary>
            public HelpCard.Content AsCard() => new HelpCard.Content { Title = PageTitle, DocPage = Page };
        }

        /// <summary>
        /// The Guide's rows, in the documentation's order. The answers' words of the retired questions are kept where they
        /// still fit; the reader's words first, never a tool's name. Refitting, which the package does not do, opens the
        /// README's Known limits (the Guide review, 2026-11-20: the most common wish of a newcomer).
        /// </summary>
        public static readonly Topic[] Topics =
        {
            new Topic
            {
                Title = "Clothing lacks the body's blendshapes", Page = AdvancedShapeTransfer.DocPage, PageTitle = "Advanced Shape Transfer",
                Line = "When you raise Belly or a shrink key on the body, the clothing does not follow and clips.",
            },
            new Topic
            {
                Title = "Clothing clips or deforms when a joint bends", Page = WeightTransfer.DocPage, PageTitle = "Weight Transfer",
                Line = "It stretches, lags behind, or clips when an elbow, knee, or hip bends in a pose or animation.",
            },
            new Topic
            {
                Title = "An updated mesh lost its blendshapes", Page = SimpleShapeTransfer.DocPage, PageTitle = "Simple Shape Transfer",
                Line = "Copy blendshapes from an older version of a mesh onto a re-exported or lightly edited one.",
            },
            new Topic
            {
                Title = "Edit a mesh by hand", Page = MeshEditor.DocPage, PageTitle = "Mesh Editor",
                Line = "Push clipping outward with Grab or Elastic Grab, paint weights, or delete, separate, or join parts.",
            },
            new Topic
            {
                Title = "Take Unity changes into Blender", Page = ExportToBlender.DocPage, PageTitle = "Take Changes into Blender",
                Line = "Export meshes with their blendshapes and weights for the Bavi Blender add-on.",
            },
            new Topic
            {
                Title = "Follow a video tutorial", Page = "Documentation~/practical-video-guides.md", PageTitle = "Practical Video Guides",
                Line = "Videos to follow along: fixing clipping, transferring weights, and setting up custom body shapes.",
            },
            new Topic
            {
                Title = "Something does not work", Page = "Documentation~/problems.md", PageTitle = "Problems and Fixes",
                Line = "A tool does not run, the Mesh Editor acts up, or a transfer result looks wrong.",
            },
            new Topic
            {
                Title = "Fit an outfit made for another avatar", Page = "README.md#known-limits", PageTitle = "Known Limits",
                Line = "This package works on clothing that already fits the body; reshaping it belongs in Blender or a refitting tool.",
            },
            new Topic
            {
                Title = "Learn the words these tools use", Page = "Documentation~/key-terms.md", PageTitle = "Key Terms",
                Line = "Mesh, blendshape, weights, clipping, Source and Target, and the other terms in the windows.",
            },
        };

        /// <summary>Every guide, for the tests.</summary>
        public static readonly HelpCard.Content[] All =
            { SimpleShapeTransfer, AdvancedShapeTransfer, ShapeTransferComponent, MeshEditor, WeightTransfer, ExportToBlender };
    }
}
