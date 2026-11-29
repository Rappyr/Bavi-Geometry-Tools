# Releasing Bavi-Geometry Tools

This repository is the package as users get it. It is exported from the maintainer's working source by
`tools/export-release.ps1`, which leaves out the tests, the development notes and old versions. Do not edit it by
hand: a change made here is overwritten by the next export. A pull request is welcome; it is merged into the working
source and comes back with the next export.

| Folder | What | In the VPM zip (the one list: `.github/package-files.txt`) |
|---|---|---|
| `Editor/`, `Runtime/`, `Native/`, `Plugins/`, `BlenderAddon/` | The package | Yes (the DLL is the recorded one, below) |
| `Documentation~/` | The pages of the documentation website (Unity ignores folders that end in `~`) | No: the website is built from it, and the tool opens the website |
| `NativePlugins~/` | The C++ source of `Plugins/x86_64/GeometrySolvers.dll`, and `DLL-BUILD.txt`: which DLL ships and the source it was built from | No: it stays here, at the release's tag |
| `.github/` | This page, the workflows, the release checks and the website's settings | No |

| Workflow | When | What |
|---|---|---|
| Release Checks (`checks.yml`) | Every push and pull request | `.github/scripts/release_checks.py`: only what `package-files.txt` lists would ship (nothing else at the root, every file in a shipped folder of an allowed type, every .meta paired, no link in a shipped page to a file that stays behind); no secrets, no e-mail addresses, no folders of the maintainer's machine, no links to the old private repository; the README credits every part the DLL contains, with its version; the committed DLL is the recorded one and its source has not changed |
| Documentation Website (`docs.yml`) | A push that changes `Documentation~/` or `.github/docs/` | Builds https://rappyr.github.io/Bavi-Geometry-Tools/ with MkDocs (`--strict`: a broken link stops it) and publishes it on GitHub Pages |
| Build DLL (`build-dll.yml`) | By hand, only when the native source changed | `GeometrySolvers.dll` compiled on a Windows runner, loaded, its version compared with the source, attested; the artifact and the lines for `DLL-BUILD.txt` in the run's summary |
| Build Release (`release.yml`) | By hand | The checks; the committed DLL's attestation; the VPM zip and `.unitypackage` with that same DLL, the Blender add-on zip and `package.json`, attached to a release (a draft by default). Staged from `package-files.txt` and the built zip and `.unitypackage` checked against it. It never compiles |

## The DLL

The DLL is the core of the transfers and rarely changes, so it is built once per change to its source, tested once, and
then shipped unchanged by every release (the owner, 2026-11-28: "Keep the DLL the same consistent and reliable ...
unless we make changes to it"). `NativePlugins~/DLL-BUILD.txt` records its sha256, the hash of the source it was built
from (`CMakeLists.txt`, `src/`, `deps/`), and the Build DLL run that made and attested it. The release checks stop when
the committed DLL is not the recorded one (a DLL rebuilt on a machine, for example with `tools/build-native.ps1`) or when
the source changed without a new DLL.

### A new DLL (only after changing `NativePlugins~/GeometrySolvers`)

1. Export and push the source change, then run **Build DLL** (`gh workflow run build-dll.yml -R Rappyr/Bavi-Geometry-Tools`).
2. Put its artifact in the working source's `Plugins/x86_64/` and run the whole test suite. Close the editors that have
   the package open first: Unity keeps a loaded DLL locked.
3. Copy the lines from the run's summary into `release/NativePlugins~/DLL-BUILD.txt` (with what was tested), export.

## Protections

| What | Why |
|---|---|
| `main` cannot be force-pushed or deleted (ruleset "Protect main") | History stays as published; the export's ordinary pushes still work |
| Release tags cannot be moved or deleted (ruleset "Protect release tags"), and published releases are immutable | A version VCC users install cannot be swapped afterwards. Check a release while it is a draft |
| Every action is pinned to a commit, and the repository refuses unpinned ones | A moved tag upstream cannot change what runs here |
| Dependabot (`dependabot.yml`) opens a pull request a month when a pinned action has a newer version | Updates are read before they run. This repository is exported: make the same change in the working source's `release/.github/workflows`, export, then close the pull request (merging it here alone would be undone by the next export) |

## Steps

1. In the working source: bump `version` in `package.json`, add its section to `release/CHANGELOG.md`
   (`## [x.y.z] - date`), and run the export with a commit message and `-Push`. Then keep the files this version
   writes, which every later version must read (the migration rule): run `tools/run-tests.ps1 -Filter ReleasedFilesTests`
   with `BAVI_CAPTURE_RELEASED` set to the version. It writes them once, under `Tests/Released~/x.y.z/`, and refuses
   a version already kept.
2. Run **Build Release** (Actions tab, or `gh workflow run release.yml -R Rappyr/Bavi-Geometry-Tools`). It makes a
   draft release. It stops if the checks fail (the DLL not the recorded one, or its source changed), if the DLL's
   attestation does not verify, if the version has no changelog entry, or if it is already released.
3. Check the draft (its assets, its notes), then publish it. The DLL needs no new test: it is the recorded one, tested
   when it was built.
4. Run **Build Repo Listing** in Bavi-Geometry-VPM (`gh workflow run build-listing.yml -R Rappyr/Bavi-Geometry-VPM`)
   so VCC sees it.
