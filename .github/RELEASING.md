# Releasing Bavi-Geometry Tools

This repository is the package as users get it. It is exported from the maintainer's working source by
`tools/export-release.ps1`, which leaves out the tests, the development notes and old versions. Do not edit it by
hand: a change made here is overwritten by the next export. A pull request is welcome; it is merged into the working
source and comes back with the next export.

| Folder | What | In the VPM zip |
|---|---|---|
| `Editor/`, `Runtime/`, `Native/`, `Plugins/`, `BlenderAddon/` | The package | Yes (the DLL is the one Build Release compiles) |
| `Documentation~/` | The user documentation (Unity ignores folders that end in `~`); also the website's pages | Yes, without `videos/` |
| `NativePlugins~/` | The C++ source of `Plugins/x86_64/GeometrySolvers.dll` | No: it stays here, at the release's tag |
| `.github/` | This page, the workflows, the release checks and the website's settings | No |

| Workflow | When | What |
|---|---|---|
| Release Checks (`checks.yml`) | Every push and pull request | `.github/scripts/release_checks.py`: no secrets, no e-mail addresses, no folders of the maintainer's machine, no links to the old private repository; the README credits every part the DLL contains, with its version |
| Documentation Website (`docs.yml`) | A push that changes `Documentation~/` or `.github/docs/` | Builds https://rappyr.github.io/Bavi-Geometry-Tools/ with MkDocs (`--strict`: a broken link stops it) and publishes it on GitHub Pages |
| Build Release (`release.yml`) | By hand | The checks; `GeometrySolvers.dll` compiled on a Windows runner, loaded, its version compared with the source, attested; the VPM zip and `.unitypackage` with that DLL, the Blender add-on zip and `package.json`, attached to a release (a draft by default) |

## Protections

| What | Why |
|---|---|
| `main` cannot be force-pushed or deleted (ruleset "Protect main") | History stays as published; the export's ordinary pushes still work |
| Release tags cannot be moved or deleted (ruleset "Protect release tags"), and published releases are immutable | A version VCC users install cannot be swapped afterwards. Test a release while it is a draft |
| Every action is pinned to a commit, and the repository refuses unpinned ones | A moved tag upstream cannot change what runs here |
| Dependabot (`dependabot.yml`) opens a pull request a month when a pinned action has a newer version | Updates are read before they run. This repository is exported: make the same change in the working source's `release/.github/workflows`, export, then close the pull request (merging it here alone would be undone by the next export) |

## Steps

1. In the working source: bump `version` in `package.json`, add its section to `release/CHANGELOG.md`
   (`## [x.y.z] - date`), and run the export with a commit message and `-Push`. Then keep the files this version
   writes, which every later version must read (the migration rule): run `tools/run-tests.ps1 -Filter ReleasedFilesTests`
   with `BAVI_CAPTURE_RELEASED` set to the version. It writes them once, under `Tests/Released~/x.y.z/`, and refuses
   a version already kept.
2. Run **Build Release** (Actions tab, or `gh workflow run release.yml -R Rappyr/Bavi-Geometry-Tools`). It makes a
   draft release. It stops if the checks fail, if the built DLL reports another version than its source, if the
   version has no changelog entry, or if it is already released.
3. Test the draft's DLL: put `Plugins/x86_64/GeometrySolvers.dll` from the draft's zip into a copy of the working
   source and run the whole test suite there. Then publish the draft.
4. Run **Build Repo Listing** in Bavi-Geometry-VPM (`gh workflow run build-listing.yml -R Rappyr/Bavi-Geometry-VPM`)
   so VCC sees it.
