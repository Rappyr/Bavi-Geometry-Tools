# SPDX-License-Identifier: GPL-3.0-or-later
# Bavi-Geometry Blender add-on. Copyright (C) 2026 the Bavi-Geometry authors.
# Free software under the GNU General Public License, version 3 or (at your option) any later version;
# see LICENSE.md at the package root. Blender requires published add-ons to be GPL-compatible.

bl_info = {
    "name": "Bavi Shape/Weight Import",
    "author": "Bird (Bavi-Geometry)",
    "version": (1, 10, 2),
    "blender": (4, 2, 0),
    "location": "View3D > Sidebar (N) > Bavi",
    "description": "Import meshes/shapes/weights exported (manifest + .bin) from the Unity package Bavi-Geometry (Tools > Bavi-Geometry > Export to Blender); auto-align the source to a target by geometry, then transfer shapes/weights onto it.",
    "category": "Import-Export",
}

import os
import json
import itertools
import bpy
import numpy as np
from bpy.props import (StringProperty, EnumProperty, FloatProperty,
                       BoolProperty, PointerProperty)
from bpy.types import PropertyGroup, Operator, Panel
from mathutils import kdtree, Matrix

# ──────────────────────────────────────────────────────────────────────────
# SECTION 1 · Loaded-document cache + binary read
# ──────────────────────────────────────────────────────────────────────────
# "gen" bumps on every (re)load so the EnumProperty item cache rebuilds exactly
# once per document — not on every redraw. Returning freshly-built item strings
# each callback frees the previous strings while Blender still holds pointers to
# them, which is the classic dynamic-enum hard crash.
_DOC = {"json": None, "data": None, "bin": None, "gen": 0}
_ENUM_ITEMS = []
_ENUM_KEY = [None]
_DT = {"f32": "<f4", "i32": "<i4"}
_MAX_SCHEMA = 6        # highest export schema this addon understands

# Shape-values preset document (separate from the mesh-transfer document).
_VDOC = {"path": None, "data": None, "gen": 0}
_PRESET_ITEMS = []
_PRESET_KEY = [None]

# Alignment tuning (sample sizes keep registration fast on 150k–300k-vertex meshes).
#   snap_rel   — clean axis-aligned fit accepted when residual ≤ snap_rel·bbox_diag
#   ang_tol_deg— a free-ICP rotation within this of an axis-aligned rotation is snapped
#   trans_rel  — translation components below trans_rel·bbox_diag are snapped to 0
_ALIGN = {"rot_sample": 3000, "icp_sample": 5000, "tgt_sample": 8000, "icp_iters": 6,
          "snap_rel": 1e-3, "ang_tol_deg": 1.0, "trans_rel": 1e-3}

# Custom-property keys that mark + track a managed source object.
_ROLE = "bavi_role"
_SRC_FILE = "bavi_src_file"
_MESH_IDX = "bavi_mesh_index"
_TARGET = "bavi_target"
_RESIDUAL = "bavi_residual"
_COLLECTION = "BAVI Transfer"


def _read(ref):
    return np.frombuffer(_DOC["bin"], _DT[ref["dtype"]], ref["length"], ref["offset"])


def _mesh_items(self, context):
    data = _DOC["data"]
    key = _DOC["gen"] if data else None
    if key == _ENUM_KEY[0] and _ENUM_ITEMS:
        return _ENUM_ITEMS                       # same string objects → no crash
    _ENUM_ITEMS.clear()
    if data and "meshes" in data:
        for i, m in enumerate(data["meshes"]):
            name = m.get("name", "mesh_%d" % i)
            _ENUM_ITEMS.append((str(i), name, "%s  (%d verts)" % (m.get("path", name), m.get("vertexCount", 0))))
    if not _ENUM_ITEMS:
        _ENUM_ITEMS.append(("-1", "<none>", "Load a file first"))
    _ENUM_KEY[0] = key
    return _ENUM_ITEMS


def _selected(props):
    data = _DOC["data"]
    if not data:
        return None
    try:
        idx = int(props.mesh_enum)
    except (ValueError, TypeError):
        return None
    meshes = data.get("meshes", [])
    return meshes[idx] if 0 <= idx < len(meshes) else None


def _safe_idx(props):
    try:
        return int(props.mesh_enum)
    except (ValueError, TypeError):
        return -1


def _validate_refs(obj, n):
    """Recursively check every binary ref {offset,length,dtype} lies inside the blob."""
    if isinstance(obj, dict):
        if "offset" in obj and "length" in obj and "dtype" in obj:
            off, length = obj["offset"], obj["length"]
            if off < 0 or length < 0 or off + length * 4 > n:
                return "binary ref out of range (offset %s, length %s, bin %d bytes)" % (off, length, n)
        for v in obj.values():
            e = _validate_refs(v, n)
            if e:
                return e
    elif isinstance(obj, list):
        for v in obj:
            e = _validate_refs(v, n)
            if e:
                return e
    return None


def _validate(data, blob):
    """Up-front manifest sanity so a bad file fails clearly instead of mid-build. None = ok."""
    meta = data.get("meta", {})
    schema = meta.get("schema")
    if schema is None:
        return "Manifest has no meta.schema — not a Bavi export?"
    if schema > _MAX_SCHEMA:
        print("[Bavi] warning: export schema %s is newer than supported %s; attempting anyway." % (schema, _MAX_SCHEMA))
    bb = meta.get("binBytes")
    if bb is not None and bb != len(blob):
        return (".bin size mismatch (manifest says %d, file is %d) — the .json/.bin pair is out "
                "of sync. Re-export." % (bb, len(blob)))
    return _validate_refs(data.get("meshes", []), len(blob))


def _load_path(path):
    """Read a .json manifest + sibling .bin into _DOC. Returns (ok, message, mesh_count)."""
    try:
        with open(path, "r", encoding="utf-8") as f:
            data = json.load(f)
        binname = data.get("meta", {}).get("bin")
        binpath = os.path.join(os.path.dirname(path), binname) if binname else os.path.splitext(path)[0] + ".bin"
        with open(binpath, "rb") as f:
            blob = f.read()
    except Exception as e:
        return False, "Load failed: %s" % e, 0
    err = _validate(data, blob)
    if err:
        return False, err, 0
    _DOC.update(json=path, data=data, bin=blob)
    _DOC["gen"] = _DOC.get("gen", 0) + 1
    return True, None, len(data.get("meshes", []))


# ──────────────────────────────────────────────────────────────────────────
# SECTION 2 · Mesh build (data is already Blender-space + rewound; UV/normals per-loop)
# ──────────────────────────────────────────────────────────────────────────
def _build_mesh(name, pos, tris, loop_normals, loop_uv, extra_uvs=None, loop_colors=None,
                tri_mat=None, material_names=None):
    vcount = pos.shape[0]
    nloops = tris.shape[0]
    ntri = nloops // 3

    me = bpy.data.meshes.new(name)
    me.vertices.add(vcount)
    me.vertices.foreach_set("co", np.ascontiguousarray(pos, dtype=np.float32).ravel())

    me.loops.add(nloops)
    me.loops.foreach_set("vertex_index", np.ascontiguousarray(tris, dtype=np.int32))
    me.polygons.add(ntri)
    me.polygons.foreach_set("loop_start", np.arange(0, nloops, 3, dtype=np.int32))
    me.polygons.foreach_set("loop_total", np.full(ntri, 3, dtype=np.int32))
    me.update(calc_edges=True)

    if loop_uv is not None and len(loop_uv) == nloops:
        uvl = me.uv_layers.new(name="UVMap")
        uvl.data.foreach_set("uv", np.ascontiguousarray(loop_uv, dtype=np.float32).ravel())

    if extra_uvs:
        for nm, arr in extra_uvs:
            if arr is not None and len(arr) == nloops:
                uvl = me.uv_layers.new(name=nm)
                uvl.data.foreach_set("uv", np.ascontiguousarray(arr, dtype=np.float32).ravel())

    if loop_colors is not None and len(loop_colors) == nloops:
        rgba = np.ascontiguousarray(loop_colors, dtype=np.float32).ravel()
        try:
            if hasattr(me, "color_attributes"):     # Blender ≥ 3.2
                ca = me.color_attributes.new(name="Color", type='FLOAT_COLOR', domain='CORNER')
                ca.data.foreach_set("color", rgba)
            else:                                    # Blender 3.0–3.1
                vc = me.vertex_colors.new(name="Color")
                vc.data.foreach_set("color", rgba)
        except Exception as e:
            print("[Bavi] vertex colors failed:", e)

    if material_names:
        for nm in material_names:
            mat = bpy.data.materials.get(nm) if nm else None
            if mat is None and nm:
                mat = bpy.data.materials.new(nm)
            me.materials.append(mat)            # None → empty slot, keeps indices aligned
    if tri_mat is not None and len(tri_mat) == ntri:
        me.polygons.foreach_set("material_index", np.ascontiguousarray(tri_mat, dtype=np.int32))

    me.polygons.foreach_set("use_smooth", np.ones(ntri, dtype=np.int8))
    if loop_normals is not None and len(loop_normals) == nloops:
        try:
            if hasattr(me, "use_auto_smooth"):     # Blender < 4.1
                me.use_auto_smooth = True
            me.normals_split_custom_set([tuple(n) for n in loop_normals])
        except Exception as e:
            print("[Bavi] custom normals failed:", e)
    me.update()
    return me


def _vgroup(obj, name):
    return obj.vertex_groups.get(name) or obj.vertex_groups.new(name=name)


def _ensure_basis(obj):
    if obj.data.shape_keys is None:
        obj.shape_key_add(name="Basis")


def _apply_weights_from_json(obj, w):
    counts = _read(w["counts"])
    bone_idx = _read(w["boneIdx"])
    weight = np.round(_read(w["weight"]), 4)
    names = w["boneNames"]
    vert_of_inf = np.repeat(np.arange(len(counts)), counts)
    for bi in np.unique(bone_idx):
        name = names[bi] if bi < len(names) else ""
        if not name:
            continue
        vg = _vgroup(obj, name)
        m = bone_idx == bi
        verts, ws = vert_of_inf[m], weight[m]
        for uw in np.unique(ws):
            vg.add(verts[ws == uw].tolist(), float(uw), 'REPLACE')


def _apply_vertex_groups(obj, vglist):
    """Build non-bone vertex groups (masks / custom) from sparse per-vertex weights."""
    for g in vglist:
        name = g.get("name")
        if not name or "idx" not in g or "weight" not in g:
            continue
        idx = _read(g["idx"])
        w = np.round(_read(g["weight"]), 4)
        vg = _vgroup(obj, name)
        for uw in np.unique(w):
            vg.add(idx[w == uw].astype(np.int64).tolist(), float(uw), 'REPLACE')


def _read_extra_uvs(mj):
    """Per-loop UV arrays for channels 1–7 present in the manifest, as (name, array)."""
    out = []
    for ch in range(1, 8):
        key = "uv%d" % ch
        if key in mj:
            out.append(("UV%d" % ch, _read(mj[key]).reshape(-1, 2)))
    return out


def _build_object(context, mj, collection, name=None):
    """Build geometry + shape keys + vertex groups + all UV/color channels. Returns (obj, positions)."""
    name = name or mj.get("name", "BaviMesh")
    pos = _read(mj["positions"]).reshape(-1, 3)
    tris = _read(mj["triangles"])
    normals = _read(mj["normals"]).reshape(-1, 3) if "normals" in mj else None
    uv0 = _read(mj["uv0"]).reshape(-1, 2) if "uv0" in mj else None
    extra_uvs = _read_extra_uvs(mj)
    colors = _read(mj["colors"]).reshape(-1, 4) if "colors" in mj else None
    tri_mat = _read(mj["materialIndex"]) if "materialIndex" in mj else None
    material_names = mj.get("materialNames")

    me = _build_mesh(name, pos, tris, normals, uv0, extra_uvs, colors, tri_mat, material_names)
    obj = bpy.data.objects.new(name, me)
    collection.objects.link(obj)

    if "blendShapes" in mj:
        _ensure_basis(obj)
        posf = pos.astype(np.float32)
        for sh in mj["blendShapes"]:
            d = _read(sh["deltas"]).reshape(-1, 3)
            sk = obj.shape_key_add(name=sh.get("name", "Shape"))
            sk.data.foreach_set("co", (posf + d).astype(np.float32).ravel())
    if "weights" in mj:
        _apply_weights_from_json(obj, mj["weights"])
    if "vertexGroups" in mj:
        _apply_vertex_groups(obj, mj["vertexGroups"])
    return obj, pos


def _vertex_uv(me):
    """First-loop UV per vertex from the active UV layer (None if absent)."""
    if not me.uv_layers or me.uv_layers.active is None:
        return None
    nloops = len(me.loops)
    uvflat = np.empty(nloops * 2, dtype=np.float64)
    me.uv_layers.active.data.foreach_get("uv", uvflat)
    uvflat = uvflat.reshape(-1, 2)
    lv = np.empty(nloops, dtype=np.int64)
    me.loops.foreach_get("vertex_index", lv)
    per = np.zeros((len(me.vertices), 2), dtype=np.float64)
    per[lv[::-1]] = uvflat[::-1]   # first loop's uv per vertex
    return per


def _local_positions(obj):
    """Mesh rest positions in object-local space."""
    me = obj.data
    n = len(me.vertices)
    co = np.empty(n * 3, dtype=np.float64)
    me.vertices.foreach_get("co", co)
    return co.reshape(-1, 3)


def _world_positions(obj):
    """Mesh rest positions in world space (object transform applied)."""
    co = _local_positions(obj)
    M = np.array(obj.matrix_world)
    return co @ M[:3, :3].T + M[:3, 3]


# ──────────────────────────────────────────────────────────────────────────
# SECTION 3 · Automatic alignment
#
# Source and target are the SAME garment geometry, but vertex order/count differ
# and the rotation/scale offset is unknown. The common case — the target is an
# FBX/import of the same asset — relates the two by an axis-aligned rotation, a
# clean scale, and a translation; we detect that exactly and SNAP to it (no ICP
# drift). Only when the snapped fit is not tight (e.g. a freely-rotated target)
# do we fall back to PCA-coarse + ICP free registration.
# ──────────────────────────────────────────────────────────────────────────
def _sample(p, n, seed):
    if len(p) <= n:
        return p
    rng = np.random.default_rng(seed)
    return p[rng.choice(len(p), n, replace=False)]


def _kdtree(points):
    kd = kdtree.KDTree(len(points))
    for i, q in enumerate(points):
        kd.insert((float(q[0]), float(q[1]), float(q[2])), i)
    kd.balance()
    return kd


def _nn_dists(kd, queries):
    out = np.empty(len(queries), dtype=np.float64)
    for i, q in enumerate(queries):
        _, idx, dist = kd.find((float(q[0]), float(q[1]), float(q[2])))
        out[i] = dist if idx is not None else np.inf
    return out


def _nn_coords(kd, queries):
    co = np.empty((len(queries), 3), dtype=np.float64)
    ok = np.ones(len(queries), dtype=bool)
    for i, q in enumerate(queries):
        c, idx, _ = kd.find((float(q[0]), float(q[1]), float(q[2])))
        if idx is None:
            ok[i] = False
        else:
            co[i] = c
    return co, ok


def _cube_rotations():
    """The 24 proper axis-aligned rotations — the FBX rotation ambiguity set."""
    mats = []
    for perm in itertools.permutations(range(3)):
        P = np.zeros((3, 3))
        for i, j in enumerate(perm):
            P[i, j] = 1.0
        for signs in itertools.product((1.0, -1.0), repeat=3):
            M = P * np.array(signs)[:, None]
            if abs(np.linalg.det(M) - 1.0) < 1e-6:
                mats.append(M)
    return mats


def _pca_axes(p):
    """Principal axes (columns) of zero-centred points, descending variance."""
    cov = (p.T @ p) / max(len(p), 1)
    w, v = np.linalg.eigh(cov)
    return v[:, np.argsort(w)[::-1]]


def _pca_candidates(src_c, tgt_c):
    """Rotations mapping source principal frame to target frame (sign-resolved)."""
    As, At = _pca_axes(src_c), _pca_axes(tgt_c)
    out = []
    for signs in itertools.product((1.0, -1.0), repeat=3):
        R = At @ np.diag(signs) @ As.T
        if np.linalg.det(R) > 0:
            out.append(R)
    return out


def _kabsch(P, Q, with_scale):
    """Best (R, s, t) minimising ||s·R·P + t − Q|| (Umeyama)."""
    Pc, Qc = P.mean(0), Q.mean(0)
    P0, Q0 = P - Pc, Q - Qc
    H = (P0.T @ Q0) / len(P)
    U, S, Vt = np.linalg.svd(H)
    d = np.sign(np.linalg.det(Vt.T @ U.T))
    R = Vt.T @ np.diag([1.0, 1.0, d]) @ U.T
    if with_scale:
        var_p = (P0 * P0).sum() / len(P)
        s = float((S * np.array([1.0, 1.0, d])).sum() / var_p) if var_p > 0 else 1.0
    else:
        s = 1.0
    t = Qc - s * (R @ Pc)
    return R, s, t


def _snap_scale(f):
    """Snap a scale ratio to the nearest clean value when within ~2% (1.0, unit factors)."""
    if f <= 0:
        return 1.0
    cands = [1e-3, 1e-2, 0.1, 1.0, 10.0, 100.0, 1e3]
    best = min(cands, key=lambda c: abs(np.log(f / c)))
    return best if abs(f / best - 1.0) < 0.02 else f


def _mat4(M3, t):
    M = np.eye(4)
    # Guard against a degenerate fit (NaN/inf) — never push a non-finite matrix into
    # matrix_world; fall back to identity (the residual will grade the fit as poor).
    if np.isfinite(M3).all() and np.isfinite(t).all():
        M[:3, :3] = M3
        M[:3, 3] = t
    return M


def _residual(src, tgt, M3, t):
    sw = _sample(src, _ALIGN["icp_sample"], 5) @ M3.T + t
    kd = _kdtree(_sample(tgt, _ALIGN["tgt_sample"], 6))
    return float(_nn_dists(kd, sw).mean())


def _refine_translation(src_s, kd_tgt, M3, t, iters):
    """Translation-only nearest-neighbour refinement (holds rotation/scale fixed).

    Corrects the centroid bias caused by split-vs-welded vertex-distribution
    differences — the raw centroid of the source (Unity split verts, duplicated
    at seams) does not coincide with the welded target's, so a centroid-only
    translation is off by that bias. Matching to nearest target points fixes it.
    """
    for _ in range(iters):
        sw = src_s @ M3.T + t
        corr, ok = _nn_coords(kd_tgt, sw)
        if ok.sum() < 4:
            break
        t = t + (corr[ok] - sw[ok]).mean(0)
    return t


def _snap_translation(t, diag, rel):
    """Zero translation components below rel·diag (a near-origin target → exact 0)."""
    if diag <= 0:
        return t
    return np.where(np.abs(t) < rel * diag, 0.0, t)


def _decompose_rs(M3):
    """Polar decomposition: M3 ≈ R · diag(scale). Returns (rotation, singular values)."""
    U, S, Vt = np.linalg.svd(M3)
    R = U @ Vt
    S = S.copy()
    if np.linalg.det(R) < 0:               # keep a proper rotation
        U = U.copy(); U[:, -1] *= -1.0
        R = U @ Vt
        S[-1] *= -1.0
    return R, S


def _nearest_cube_rotation(R):
    """Nearest of the 24 axis-aligned rotations to R, with the angular gap in degrees."""
    best, best_ang = None, np.inf
    for C in _cube_rotations():
        c = (np.trace(R.T @ C) - 1.0) / 2.0
        ang = np.degrees(np.arccos(max(-1.0, min(1.0, c))))
        if ang < best_ang:
            best_ang, best = ang, C
    return best, best_ang


def _align_info(mode, M3, t, resid):
    """Decompose the final transform for a transparent, human-readable readout."""
    loc, rot, scl = Matrix(_mat4(M3, t).tolist()).decompose()
    e = rot.to_euler()
    return {
        "mode": mode,
        "euler_deg": (np.degrees(e.x), np.degrees(e.y), np.degrees(e.z)),
        "scale": (scl.x, scl.y, scl.z),
        "pos": (loc.x, loc.y, loc.z),
        "residual": resid,
    }


def _compute_alignment(src, tgt, match_scale=True, do_icp=True, snap=True):
    """Register source-local points onto target-world points.

    Returns (4x4 matrix mapping source-local → target world, residual, info dict).
    Pipeline:
      1. centroid + RMS scale of each set; raw scale ratio f.
      2. rotation candidates scored by nearest-neighbour RMS in normalised space:
         the 24 axis-aligned rotations (FBX ambiguity) + PCA principal-frame ones.
      3. SNAP hypothesis — best axis-aligned rotation R0, scale snapped to a clean
         value, translation by CORRESPONDENCE (not raw centroid). If its residual is
         tight (≤ snap_rel·diag) → return that exact, clean transform.
      4. else FREE fit — PCA-coarse + ICP (Umeyama). Then a final-snap attempt: if
         the fitted rotation is within ang_tol of an axis-aligned rotation and the
         scale is near a clean value, snap both and re-derive translation; accept if
         the residual doesn't worsen.
    """
    src = np.asarray(src, dtype=np.float64)
    tgt = np.asarray(tgt, dtype=np.float64)

    src_c, tgt_c = src.mean(0), tgt.mean(0)
    src0, tgt0 = src - src_c, tgt - tgt_c
    s_src = float(np.sqrt((src0 * src0).sum(1).mean())) or 1.0
    s_tgt = float(np.sqrt((tgt0 * tgt0).sum(1).mean())) or 1.0
    f = (s_tgt / s_src) if match_scale else 1.0
    diag = float(np.linalg.norm(tgt.max(0) - tgt.min(0)))

    # Rotation candidates scored in unit-RMS-normalised space.
    src_n = _sample(src0 / s_src, _ALIGN["rot_sample"], 1)
    tgt_n = _sample(tgt0 / s_tgt, _ALIGN["rot_sample"], 2)
    kd_n = _kdtree(tgt_n)

    def score(R):
        d = _nn_dists(kd_n, src_n @ R.T)
        return float(np.sqrt((d * d).mean()))

    cube = _cube_rotations()
    best_cube_score, best_idx = min((score(R), i) for i, R in enumerate(cube))
    R0 = cube[best_idx]

    # Full-space samples reused for translation refinement + residuals.
    src_s = _sample(src, _ALIGN["icp_sample"], 3)
    kd_t = _kdtree(_sample(tgt, _ALIGN["tgt_sample"], 4))

    # (3) Snapped axis-aligned hypothesis with correspondence translation.
    if snap:
        f_snap = _snap_scale(f) if match_scale else 1.0
        M3 = f_snap * R0
        t = _refine_translation(src_s, kd_t, M3, tgt_c - M3 @ src_c, _ALIGN["icp_iters"])
        resid = _residual(src, tgt, M3, t)
        if diag > 0 and resid <= _ALIGN["snap_rel"] * diag:
            t = _snap_translation(t, diag, _ALIGN["trans_rel"])
            return _mat4(M3, t), resid, _align_info("axis-snapped", M3, t, resid)

    # (4) Free fit: best of cube + PCA coarse, then ICP refine.
    best_R, best_s = R0, best_cube_score
    for R in _pca_candidates(src_n, tgt_n):
        sc = score(R)
        if sc < best_s:
            best_s, best_R = sc, R
    M3 = f * best_R
    t = tgt_c - M3 @ src_c
    if do_icp:
        for _ in range(_ALIGN["icp_iters"]):
            sw = src_s @ M3.T + t
            corr, ok = _nn_coords(kd_t, sw)
            if ok.sum() < 4:
                break
            Rk, sk, tk = _kabsch(sw[ok], corr[ok], match_scale)
            M3 = sk * (Rk @ M3)
            t = sk * (Rk @ t) + tk
    resid = _residual(src, tgt, M3, t)

    # Final-snap the free result when it's essentially axis-aligned + clean-scaled.
    if snap and diag > 0:
        R, sing = _decompose_rs(M3)
        C, ang = _nearest_cube_rotation(R)
        s_uniform = float(sing.mean())
        s_clean = _snap_scale(s_uniform) if match_scale else 1.0
        scale_ok = (abs(s_uniform / s_clean - 1.0) < 0.02) if match_scale else True
        if ang <= _ALIGN["ang_tol_deg"] and scale_ok:
            M3s = s_clean * C
            ts = _refine_translation(src_s, kd_t, M3s, tgt_c - M3s @ src_c, _ALIGN["icp_iters"])
            resid_s = _residual(src, tgt, M3s, ts)
            if resid_s <= resid + _ALIGN["snap_rel"] * diag:
                ts = _snap_translation(ts, diag, _ALIGN["trans_rel"])
                return _mat4(M3s, ts), resid_s, _align_info("icp-snapped", M3s, ts, resid_s)

    return _mat4(M3, t), resid, _align_info("icp-free", M3, t, resid)


def _grade(resid, diag):
    if diag <= 0:
        return "n/a"
    r = resid / diag
    if r < 1e-3:
        return "excellent"
    if r < 1e-2:
        return "good"
    if r < 5e-2:
        return "rough — verify overlay"
    return "poor — likely wrong target"


def _vcount_suffix(src_obj, tgt):
    """A note when the source vert count differs from the target's (order differs regardless)."""
    sn, tn = len(src_obj.data.vertices), len(tgt.data.vertices)
    return "" if sn == tn else "  | NOTE verts %d vs target %d differ" % (sn, tn)


def _align_report(info, diag):
    """Build (panel status, console line) from an alignment info dict — no black box."""
    e, s, p = info["euler_deg"], info["scale"], info["pos"]
    grade = _grade(info["residual"], diag)
    status = "[%s] rot(%.1f,%.1f,%.1f) s%.3f | res %.5f (%s)" % (
        info["mode"], e[0], e[1], e[2], s[0], info["residual"], grade)
    console = ("[Bavi] align [%s]: rot(%.2f, %.2f, %.2f)  scale(%.4f, %.4f, %.4f)  "
               "pos(%.5f, %.5f, %.5f)  residual %.6f (%s)") % (
        info["mode"], e[0], e[1], e[2], s[0], s[1], s[2],
        p[0], p[1], p[2], info["residual"], grade)
    return status, console


# ──────────────────────────────────────────────────────────────────────────
# SECTION 4 · Managed source object (named · tracked · locked · single-instance)
# ──────────────────────────────────────────────────────────────────────────
def _bavi_collection(context):
    coll = bpy.data.collections.get(_COLLECTION)
    if coll is None:
        coll = bpy.data.collections.new(_COLLECTION)
        context.scene.collection.children.link(coll)
    return coll


def _find_source_obj(src_file, mesh_index):
    for o in bpy.data.objects:
        if (o.get(_ROLE) == "source" and o.get(_SRC_FILE) == src_file
                and o.get(_MESH_IDX) == mesh_index):
            return o
    return None


def _lock_object(obj, lock=True):
    obj.lock_location = (lock, lock, lock)
    obj.lock_rotation = (lock, lock, lock)
    obj.lock_scale = (lock, lock, lock)


def _apply_alignment(obj, matrix, resid):
    obj.matrix_world = Matrix(matrix.tolist())
    obj[_RESIDUAL] = float(resid)
    _lock_object(obj, True)


def _remove_source(obj):
    """Delete a managed source object and its now-orphaned mesh datablock."""
    if obj is None:
        return
    me = obj.data
    bpy.data.objects.remove(obj, do_unlink=True)
    if me is not None and me.users == 0:
        bpy.data.meshes.remove(me)


def _cleanup_collection():
    """Remove the BAVI Transfer collection once it holds no objects."""
    coll = bpy.data.collections.get(_COLLECTION)
    if coll is not None and len(coll.objects) == 0:
        bpy.data.collections.remove(coll)


def _popup_report(title, lines, icon='INFO'):
    """Show a floating report popup (alongside the console) so results aren't buried.

    Defensive: a popup failure (e.g. no window) must never abort an already-completed transfer.
    """
    def draw(self, context):
        col = self.layout.column(align=True)
        for ln in lines:
            col.label(text=ln)
    try:
        wm = bpy.context.window_manager
        if wm is not None:
            wm.popup_menu(draw, title=title, icon=icon)
    except Exception as e:
        print("[Bavi] popup failed:", e)


# ──────────────────────────────────────────────────────────────────────────
# SECTION 5 · Matching + transfer (proven core, reused unchanged)
# ──────────────────────────────────────────────────────────────────────────
def _build_mapping(props, src, tgt, src_world):
    tme = tgt.data
    tn = len(tme.vertices)
    mode = props.match_mode

    if mode == 'VERTEX_ORDER':
        if tn != src_world.shape[0]:
            return None, ("Vertex Order needs equal counts (target %d vs source %d). "
                          "Different meshes won't match by index — use Position or UV."
                          % (tn, src_world.shape[0]))
        return np.arange(tn), None

    if mode == 'NEAREST':
        kd = kdtree.KDTree(src_world.shape[0])
        for i, p in enumerate(src_world):
            kd.insert((float(p[0]), float(p[1]), float(p[2])), i)
        kd.balance()
        TM = np.array(tgt.matrix_world)
        tco = np.empty(tn * 3, dtype=np.float64)
        tme.vertices.foreach_get("co", tco)
        tworld = tco.reshape(-1, 3) @ TM[:3, :3].T + TM[:3, 3]
        tol = props.tolerance
        out = np.full(tn, -1, dtype=np.int64)
        for t in range(tn):
            co, idx, dist = kd.find((tworld[t, 0], tworld[t, 1], tworld[t, 2]))
            if idx is not None and (tol <= 0.0 or dist <= tol):
                out[t] = idx
        return out, None

    if mode == 'UV':
        suv = _vertex_uv(src.data)
        tuv = _vertex_uv(tme)
        if suv is None:
            return None, "Source mesh has no active UV map."
        if tuv is None:
            return None, "Target mesh has no active UV map."
        kd = kdtree.KDTree(suv.shape[0])
        for i in range(suv.shape[0]):
            kd.insert((float(suv[i, 0]), float(suv[i, 1]), 0.0), i)
        kd.balance()
        out = np.full(tn, -1, dtype=np.int64)
        for t in range(tn):
            co, idx, dist = kd.find((tuv[t, 0], tuv[t, 1], 0.0))
            out[t] = idx if idx is not None else -1
        return out, None

    return None, "Unknown match mode."


def _transfer_weights(src, tgt, mapping):
    sme = src.data
    sgnames = [g.name for g in src.vertex_groups]
    if not sgnames:
        return 0
    # Source per-vertex (group_index, weight)
    src_w = [[(g.group, g.weight) for g in v.groups] for v in sme.vertices]
    # Collect target verts per (group name, quantized weight) to batch vg.add
    groups = {}
    for t in range(len(tgt.data.vertices)):
        s = mapping[t]
        if s < 0:
            continue
        for gi, w in src_w[s]:
            if gi >= len(sgnames):
                continue
            groups.setdefault(sgnames[gi], {}).setdefault(round(w, 4), []).append(t)
    for name, byw in groups.items():
        vg = _vgroup(tgt, name)
        for qw, verts in byw.items():
            vg.add(verts, qw, 'REPLACE')
    return len(groups)


def _transfer_shapes(src, tgt, mapping, valid, src_lin3, tgt_inv3, overwrite):
    """Map source-local shape-key deltas → world → target-local; write shape keys on tgt.

    Returns (added, skipped, overwritten). A target shape key with the same name is replaced
    in place when overwrite is True, or left untouched (skipped) when False — never duplicated
    with a .001 suffix.
    """
    sme = src.data
    if sme.shape_keys is None:
        return 0, 0, 0
    kbs = sme.shape_keys.key_blocks
    basis = kbs[0]
    sn = len(sme.vertices)
    bco = np.empty(sn * 3, dtype=np.float64)
    basis.data.foreach_get("co", bco)
    bco = bco.reshape(-1, 3)

    _ensure_basis(tgt)
    tkeys = tgt.data.shape_keys.key_blocks
    tref = tgt.data.shape_keys.reference_key
    tn = len(tgt.data.vertices)
    tb = np.empty(tn * 3, dtype=np.float64)
    tref.data.foreach_get("co", tb)
    tb = tb.reshape(-1, 3)

    added = skipped = overwritten = 0
    for kb in kbs:
        if kb == basis:
            continue
        existing = tkeys.get(kb.name)
        if existing is not None and existing != tref:
            if not overwrite:
                skipped += 1
                continue
            sk = existing
            overwritten += 1
        else:
            sk = tgt.shape_key_add(name=kb.name)
            added += 1
        kco = np.empty(sn * 3, dtype=np.float64)
        kb.data.foreach_get("co", kco)
        d_local = kco.reshape(-1, 3) - bco                  # source-local delta
        tgt_d = (d_local @ src_lin3.T) @ tgt_inv3.T          # → world → target-local
        co = tb.copy()
        co[valid] = tb[valid] + tgt_d[mapping[valid]]
        sk.data.foreach_set("co", co.astype(np.float32).ravel())
    return added, skipped, overwritten


def _transfer_core(props, src, tgt):
    """Match src→tgt in world space + apply shapes/weights.
    Returns (mapped, tn, (added, skipped, overwritten), n_groups, err)."""
    sme, tme = src.data, tgt.data
    sn, tn = len(sme.vertices), len(tme.vertices)
    SM = np.array(src.matrix_world)
    SM3 = SM[:3, :3]
    tgt_inv3 = np.array(tgt.matrix_world.inverted().to_3x3())

    sco = np.empty(sn * 3, dtype=np.float64)
    sme.vertices.foreach_get("co", sco)
    src_world = sco.reshape(-1, 3) @ SM3.T + SM[:3, 3]

    mapping, merr = _build_mapping(props, src, tgt, src_world)
    if mapping is None:
        return 0, tn, (0, 0, 0), 0, merr
    valid = mapping >= 0
    mapped = int(valid.sum())
    sh = (_transfer_shapes(src, tgt, mapping, valid, SM3, tgt_inv3, props.overwrite_shapes)
          if props.apply_shapes else (0, 0, 0))
    n_w = _transfer_weights(src, tgt, mapping) if props.apply_weights else 0
    tme.update()
    return mapped, tn, sh, n_w, None


def _build_align_one(context, mj, mesh_index, tgt, props):
    """Build/replace the managed source for (loaded file, mesh_index) and align it onto tgt.
    Single-instance: drops any prior managed object for this (file, mesh). Returns
    (obj, residual, info, diag); also seeds props.tolerance from the residual."""
    name = mj.get("name", "BaviMesh")
    old = _find_source_obj(_DOC["json"], mesh_index)
    if old is not None:
        bpy.data.objects.remove(old, do_unlink=True)

    obj, pos = _build_object(context, mj, _bavi_collection(context), "BAVI_Source__" + name)
    obj[_ROLE] = "source"
    obj[_SRC_FILE] = _DOC["json"]
    obj[_MESH_IDX] = mesh_index
    obj[_TARGET] = tgt.name
    obj.display_type = 'WIRE'
    obj.show_in_front = False

    tgt_world = _world_positions(tgt)
    M, resid, info = _compute_alignment(pos.astype(np.float64), tgt_world,
                                        props.match_scale, props.icp_refine, props.snap_exact)
    _apply_alignment(obj, M, resid)
    props.tolerance = max(resid * 2.0, 1e-5)
    diag = float(np.linalg.norm(tgt_world.max(0) - tgt_world.min(0)))
    return obj, resid, info, diag


# ──────────────────────────────────────────────────────────────────────────
# SECTION 6 · Operators
# ──────────────────────────────────────────────────────────────────────────
class BAVI_OT_load(Operator):
    bl_idname = "bavi.load"
    bl_label = "Load"
    bl_description = "Load a Bavi export (.json manifest + sibling .bin)"

    def execute(self, context):
        props = context.scene.bavi_import
        ok, msg, n = _load_path(bpy.path.abspath(props.filepath))
        if not ok:
            self.report({'ERROR'}, msg)
            return {'CANCELLED'}
        if n:
            props.mesh_enum = "0"
        props.align_status = ""
        self.report({'INFO'}, "Loaded %d mesh(es)." % n)
        return {'FINISHED'}


class BAVI_OT_reload(Operator):
    bl_idname = "bavi.reload"
    bl_label = "Reload"
    bl_description = "Re-read the currently loaded files from disk (use after re-exporting / overwriting them in Unity)"

    def execute(self, context):
        props = context.scene.bavi_import
        if not _DOC["json"]:
            self.report({'ERROR'}, "Nothing loaded yet — use Load first.")
            return {'CANCELLED'}
        prev = props.mesh_enum
        ok, msg, n = _load_path(_DOC["json"])
        if not ok:
            self.report({'ERROR'}, msg)
            return {'CANCELLED'}
        try:
            props.mesh_enum = prev if (0 <= int(prev) < n) else ("0" if n else prev)
        except (ValueError, TypeError):
            if n:
                props.mesh_enum = "0"
        self.report({'INFO'}, "Reloaded %d mesh(es)." % n)
        return {'FINISHED'}


class BAVI_OT_import_standalone(Operator):
    bl_idname = "bavi.import_standalone"
    bl_options = {'REGISTER', 'UNDO'}
    bl_label = "Import (standalone)"
    bl_description = ("Build the selected export mesh as a plain object — at the origin, or (with "
                      "'Align by name') aligned onto the same-named scene object. Note: triangulated "
                      "and not in the original vertex order.")

    def execute(self, context):
        props = context.scene.bavi_import
        mj = _selected(props)
        if mj is None:
            self.report({'ERROR'}, "No mesh selected (load a file first).")
            return {'CANCELLED'}
        name = mj.get("name", "BaviMesh")

        tgt = None
        if props.standalone_align:
            matches = [o for o in context.scene.objects
                       if o.type == 'MESH' and o.get(_ROLE) != "source" and o.name == name]
            if len(matches) == 0:
                self.report({'WARNING'}, "Skipped '%s': no scene object with that exact name to align to." % name)
                return {'CANCELLED'}
            if len(matches) > 1:
                self.report({'WARNING'}, "Skipped '%s': %d scene objects share that name." % (name, len(matches)))
                return {'CANCELLED'}
            tgt = matches[0]

        obj, pos = _build_object(context, mj, context.collection, name)
        for o in context.selected_objects:
            o.select_set(False)
        obj.select_set(True)
        context.view_layer.objects.active = obj

        lines = ["Imported '%s' (%d verts)" % (obj.name, len(obj.data.vertices))]
        if tgt is not None:
            tw = _world_positions(tgt)
            M, resid, info = _compute_alignment(pos.astype(np.float64), tw,
                                                props.match_scale, props.icp_refine, props.snap_exact)
            obj.matrix_world = Matrix(M.tolist())
            diag = float(np.linalg.norm(tw.max(0) - tw.min(0)))
            status, console = _align_report(info, diag)
            print(console)
            lines.append("Aligned → %s %s" % (tgt.name, status))
            suffix = _vcount_suffix(obj, tgt)
            if suffix:
                lines.append(suffix.strip(" |"))
        _popup_report("Bavi Import", lines)
        self.report({'INFO'}, lines[0])
        return {'FINISHED'}


class BAVI_OT_build_align(Operator):
    bl_idname = "bavi.build_align"
    bl_options = {'REGISTER', 'UNDO'}
    bl_label = "Build & Align"
    bl_description = ("Build the selected export mesh as a managed source object (geometry + "
                      "shape keys + vertex groups) and auto-align it onto the Target by geometry")

    def execute(self, context):
        props = context.scene.bavi_import
        mj = _selected(props)
        if mj is None:
            self.report({'ERROR'}, "No mesh selected (load a file first).")
            return {'CANCELLED'}
        tgt = props.target_object
        if tgt is None or tgt.type != 'MESH':
            self.report({'ERROR'}, "Pick a Target mesh object first.")
            return {'CANCELLED'}

        obj, resid, info, diag = _build_align_one(context, mj, _safe_idx(props), tgt, props)
        suffix = _vcount_suffix(obj, tgt)
        status, console = _align_report(info, diag)
        print(console + suffix)
        props.align_status = status + suffix
        self.report({'INFO'}, "Aligned '%s' → %s %s%s" % (mj.get("name", "BaviMesh"), tgt.name, status, suffix))
        return {'FINISHED'}


class BAVI_OT_realign(Operator):
    bl_idname = "bavi.realign"
    bl_options = {'REGISTER', 'UNDO'}
    bl_label = "Re-detect"
    bl_description = "Recompute the alignment of the existing source object onto the current Target (no rebuild)"

    def execute(self, context):
        props = context.scene.bavi_import
        src = _find_source_obj(_DOC["json"], _safe_idx(props))
        if src is None:
            self.report({'ERROR'}, "No managed source object — run Build & Align first.")
            return {'CANCELLED'}
        tgt = props.target_object
        if tgt is None or tgt.type != 'MESH':
            self.report({'ERROR'}, "Pick a Target mesh object first.")
            return {'CANCELLED'}

        src[_TARGET] = tgt.name
        src.show_in_front = False
        tgt_world = _world_positions(tgt)
        M, resid, info = _compute_alignment(_local_positions(src), tgt_world,
                                            props.match_scale, props.icp_refine, props.snap_exact)
        _apply_alignment(src, M, resid)
        diag = float(np.linalg.norm(tgt_world.max(0) - tgt_world.min(0)))
        props.tolerance = max(resid * 2.0, 1e-5)
        status, console = _align_report(info, diag)
        print(console)
        props.align_status = status
        self.report({'INFO'}, "Re-detected → %s %s" % (tgt.name, status))
        return {'FINISHED'}


class BAVI_OT_unlock(Operator):
    bl_idname = "bavi.unlock"
    bl_options = {'REGISTER', 'UNDO'}
    bl_label = "Unlock / Lock"
    bl_description = "Toggle the transform lock on the source object so you can nudge the alignment by hand"

    def execute(self, context):
        props = context.scene.bavi_import
        src = _find_source_obj(_DOC["json"], _safe_idx(props))
        if src is None:
            self.report({'ERROR'}, "No managed source object — run Build & Align first.")
            return {'CANCELLED'}
        now_locked = bool(src.lock_location[0])
        _lock_object(src, not now_locked)
        self.report({'INFO'}, "Source %s." % ("unlocked — adjust freely" if now_locked else "locked"))
        return {'FINISHED'}


class BAVI_OT_transfer(Operator):
    bl_idname = "bavi.transfer"
    bl_options = {'REGISTER', 'UNDO'}
    bl_label = "Transfer"
    bl_description = "Transfer shape keys / vertex groups from the aligned source object onto the Target, matched in world space"

    def execute(self, context):
        props = context.scene.bavi_import
        tgt = props.target_object
        if tgt is None or tgt.type != 'MESH':
            self.report({'ERROR'}, "Pick a Target mesh object first.")
            return {'CANCELLED'}
        src = _find_source_obj(_DOC["json"], _safe_idx(props))
        if src is None:
            self.report({'ERROR'}, "No managed source object — run Build & Align first.")
            return {'CANCELLED'}

        src_name = src.name
        mapped, tn, sh, n_w, err = _transfer_core(props, src, tgt)
        if err:
            self.report({'ERROR'}, err)
            return {'CANCELLED'}
        added, skipped, over = sh
        line = ("'%s' → '%s': mapped %d/%d  |  shapes +%d ~%d skipped %d  |  vertex groups %d"
                % (src_name, tgt.name, mapped, tn, added, over, skipped, n_w))
        if props.cleanup_source:
            _remove_source(src)
            _cleanup_collection()
        _popup_report("Bavi Transfer", [line])
        self.report({'INFO'}, line)
        return {'FINISHED'}


class BAVI_OT_batch_by_name(Operator):
    bl_idname = "bavi.batch_by_name"
    bl_options = {'REGISTER', 'UNDO'}
    bl_label = "Match & Transfer All by Name"
    bl_description = ("For every mesh in the loaded export, find the scene object with the exact "
                      "same name, then Build & Align + Transfer onto it. Per-mesh results print to "
                      "the console; meshes with no match (or an ambiguous match) are skipped.")

    def execute(self, context):
        props = context.scene.bavi_import
        data = _DOC["data"]
        if not data or not data.get("meshes"):
            self.report({'ERROR'}, "Load a file first.")
            return {'CANCELLED'}

        lines, n_ok, n_skip = [], 0, 0
        for i, mj in enumerate(data["meshes"]):
            name = mj.get("name", "mesh_%d" % i)
            matches = [o for o in context.scene.objects
                       if o.type == 'MESH' and o.get(_ROLE) != "source" and o.name == name]
            if len(matches) == 0:
                lines.append("· %s — skipped: no scene object named '%s'" % (name, name))
                n_skip += 1
                continue
            if len(matches) > 1:
                lines.append("· %s — skipped: %d scene objects named '%s'" % (name, len(matches), name))
                n_skip += 1
                continue
            tgt = matches[0]
            try:
                obj, resid, info, diag = _build_align_one(context, mj, i, tgt, props)
                mapped, tn, sh, n_w, err = _transfer_core(props, obj, tgt)
            except Exception as e:
                lines.append("%s → %s — failed: %s" % (name, tgt.name, e))
                n_skip += 1
                continue
            if err:
                lines.append("%s → %s — transfer failed: %s" % (name, tgt.name, err))
                n_skip += 1
                continue
            added, skipped, over = sh
            lines.append("%s → %s [%s] res %.5f (%s) | %d/%d  sh +%d ~%d skip%d  w %d%s" % (
                name, tgt.name, info["mode"], resid, _grade(resid, diag), mapped, tn,
                added, over, skipped, n_w, _vcount_suffix(obj, tgt)))
            if props.cleanup_source:
                _remove_source(obj)
            n_ok += 1

        if props.cleanup_source:
            _cleanup_collection()
        summary = "Batch: %d transferred, %d skipped" % (n_ok, n_skip)
        print("[Bavi] " + summary)
        for ln in lines:
            print("   " + ln)
        props.align_status = summary
        _popup_report("Bavi Batch — " + summary, lines if lines else ["(no meshes)"])
        self.report({'WARNING'} if n_skip else {'INFO'}, summary)
        return {'FINISHED'}


# ──────────────────────────────────────────────────────────────────────────
# SECTION 6b · Shape-value presets (slider weights, NOT geometry)
#
# A lightweight JSON file stores named snapshots of shape-key values (Unity
# 0–100 scale).  Values are converted to/from Blender's 0.0–1.0 on the fly.
# Multiple presets can accumulate in one file; the panel lets you cycle
# through them with ◄ / ► to flip between saved poses.
# ──────────────────────────────────────────────────────────────────────────
def _preset_items(self, context):
    data = _VDOC["data"]
    key = _VDOC["gen"] if data else None
    if key == _PRESET_KEY[0] and _PRESET_ITEMS:
        return _PRESET_ITEMS
    _PRESET_ITEMS.clear()
    if data and "presets" in data:
        for i, p in enumerate(data["presets"]):
            name = p.get("name", "Preset %d" % i)
            src = p.get("source", "?")
            n = len(p.get("shapes", []))
            _PRESET_ITEMS.append((str(i), name, "%s (%d shapes, from %s)" % (name, n, src)))
    if not _PRESET_ITEMS:
        _PRESET_ITEMS.append(("-1", "<none>", "Load a values file first"))
    _PRESET_KEY[0] = key
    return _PRESET_ITEMS


# The highest shape values file `version` this add-on reads, as Unity's BlendShapeValuesIO.CurrentVersion.
# A file of a higher version was written by a newer Bavi-Geometry: it is neither read nor written here
# (Docs/48 in the Unity package: a newer file is never guessed at and never rewritten).
_MAX_VALUES_VERSION = 1


def _load_values_file(path):
    """Read a .bsvalues.json into _VDOC.  Returns (ok, message, preset_count)."""
    try:
        with open(path, "r", encoding="utf-8") as f:
            data = json.load(f)
    except Exception as e:
        return False, "Load failed: %s" % e, 0
    if not isinstance(data, dict) or data.get("format") != "bavi_blendshape_values":
        return False, "Not a Bavi blendshape-values file.", 0
    version = data.get("version", 1)
    if not isinstance(version, int) or isinstance(version, bool):
        return False, "Not a Bavi blendshape-values file (its version is not a number).", 0
    if version > _MAX_VALUES_VERSION:
        return False, ("Written by a newer Bavi-Geometry (version %d; this add-on reads up to %d). "
                       "It was left as it is. Update the add-on." % (version, _MAX_VALUES_VERSION)), 0
    if not isinstance(data.get("presets", []), list):
        return False, "Not a Bavi blendshape-values file (its presets are not a list).", 0
    _VDOC.update(path=path, data=data)
    _VDOC["gen"] = _VDOC.get("gen", 0) + 1
    return True, None, len(data.get("presets", []))


def _save_values_file():
    """Write _VDOC["data"] back to _VDOC["path"]."""
    with open(_VDOC["path"], "w", encoding="utf-8") as f:
        json.dump(_VDOC["data"], f, indent=2, ensure_ascii=False)
    _VDOC["gen"] = _VDOC.get("gen", 0) + 1


def _apply_preset_to_obj(obj, preset):
    """Set shape-key values from a preset dict. Returns (applied, skipped)."""
    if obj is None or obj.data.shape_keys is None:
        return 0, 0
    kbs = obj.data.shape_keys.key_blocks
    by_name = {kb.name: kb for kb in kbs}
    applied = skipped = 0
    for entry in preset.get("shapes", []):
        name = entry.get("name", "")
        kb = by_name.get(name)
        if kb is not None and kb != kbs[0]:          # skip Basis
            kb.value = entry.get("value", 0.0) / 100.0
            applied += 1
        else:
            skipped += 1
    return applied, skipped


class BAVI_OT_values_load(Operator):
    bl_idname = "bavi.values_load"
    bl_label = "Load"
    bl_description = "Load a .bsvalues.json preset file"

    def execute(self, context):
        props = context.scene.bavi_import
        path = bpy.path.abspath(props.values_filepath)
        ok, msg, n = _load_values_file(path)
        if not ok:
            self.report({'ERROR'}, msg)
            return {'CANCELLED'}
        if n:
            props.preset_enum = "0"
        self.report({'INFO'}, "Loaded %d preset(s)." % n)
        return {'FINISHED'}


class BAVI_OT_values_export(Operator):
    bl_idname = "bavi.values_export"
    bl_label = "Save Current"
    bl_options = {'REGISTER', 'UNDO'}
    bl_description = ("Save the active object's current shape-key values as a new preset "
                      "in the loaded values file (creates the file if it doesn't exist)")

    def execute(self, context):
        props = context.scene.bavi_import
        obj = props.values_object
        if obj is None or obj.type != 'MESH' or obj.data.shape_keys is None:
            self.report({'ERROR'}, "Pick a mesh with shape keys.")
            return {'CANCELLED'}
        path = bpy.path.abspath(props.values_filepath)
        if not path:
            self.report({'ERROR'}, "Set a values file path first.")
            return {'CANCELLED'}

        # Add to the file when it can be read; create it when there is none. A file that is there and
        # cannot be read (another file, damaged, or newer) is left as it is: it used to be replaced by a
        # file holding only the new preset.
        if os.path.isfile(path):
            ok, msg, _ = _load_values_file(path)
            if not ok:
                self.report({'ERROR'}, "Nothing was saved. %s" % msg)
                return {'CANCELLED'}
        elif _VDOC["data"] is None or _VDOC.get("path") != path:
            _VDOC.update(path=path, data={
                "format": "bavi_blendshape_values", "version": _MAX_VALUES_VERSION,
                "meshName": obj.data.name, "presets": []})

        kbs = obj.data.shape_keys.key_blocks
        shapes = []
        for kb in kbs:
            if kb == kbs[0]:                          # skip Basis
                continue
            val = kb.value * 100.0                    # Blender 0–1 → Unity 0–100
            if not props.values_include_zeros and abs(val) < 0.001:
                continue
            shapes.append({"name": kb.name, "value": round(val, 4)})

        preset_name = props.values_preset_name.strip()
        if not preset_name:
            import datetime
            preset_name = datetime.datetime.now().strftime("%Y-%m-%d %H:%M:%S")

        _VDOC["data"].setdefault("presets", []).append({
            "name": preset_name, "source": "Blender", "shapes": shapes})
        _save_values_file()

        # Select the newly added preset
        idx = len(_VDOC["data"]["presets"]) - 1
        props.preset_enum = str(idx)

        self.report({'INFO'}, "Saved '%s' with %d shape(s)." % (preset_name, len(shapes)))
        return {'FINISHED'}


class BAVI_OT_values_apply(Operator):
    bl_idname = "bavi.values_apply"
    bl_label = "Apply"
    bl_options = {'REGISTER', 'UNDO'}
    bl_description = "Apply the selected preset's values to the object's shape keys"

    def execute(self, context):
        props = context.scene.bavi_import
        obj = props.values_object
        if obj is None or obj.type != 'MESH' or obj.data.shape_keys is None:
            self.report({'ERROR'}, "Pick a mesh with shape keys.")
            return {'CANCELLED'}
        data = _VDOC["data"]
        if not data or not data.get("presets"):
            self.report({'ERROR'}, "No presets loaded.")
            return {'CANCELLED'}
        try:
            idx = int(props.preset_enum)
        except (ValueError, TypeError):
            idx = -1
        presets = data["presets"]
        if idx < 0 or idx >= len(presets):
            self.report({'ERROR'}, "Invalid preset index.")
            return {'CANCELLED'}
        preset = presets[idx]
        applied, skipped = _apply_preset_to_obj(obj, preset)
        self.report({'INFO'}, "'%s': applied %d, skipped %d" % (preset.get("name", "?"), applied, skipped))
        return {'FINISHED'}


class BAVI_OT_values_cycle(Operator):
    bl_idname = "bavi.values_cycle"
    bl_label = "Cycle Preset"
    bl_options = {'REGISTER', 'UNDO'}
    bl_description = "Select and apply the next or previous preset"

    direction: bpy.props.IntProperty(default=1)

    def execute(self, context):
        props = context.scene.bavi_import
        data = _VDOC["data"]
        if not data or not data.get("presets"):
            self.report({'ERROR'}, "No presets loaded.")
            return {'CANCELLED'}
        n = len(data["presets"])
        try:
            idx = int(props.preset_enum)
        except (ValueError, TypeError):
            idx = 0
        idx = (idx + self.direction) % n
        props.preset_enum = str(idx)

        obj = props.values_object
        if obj is not None and obj.type == 'MESH' and obj.data.shape_keys is not None:
            preset = data["presets"][idx]
            applied, _ = _apply_preset_to_obj(obj, preset)
            self.report({'INFO'}, "[%d/%d] '%s' (%d applied)" % (idx + 1, n, preset.get("name", "?"), applied))
        else:
            self.report({'INFO'}, "[%d/%d] %s" % (idx + 1, n, data["presets"][idx].get("name", "?")))
        return {'FINISHED'}


class BAVI_OT_values_delete(Operator):
    bl_idname = "bavi.values_delete"
    bl_label = "Delete Preset"
    bl_options = {'REGISTER', 'UNDO'}
    bl_description = "Remove the selected preset from the file"

    def execute(self, context):
        props = context.scene.bavi_import
        data = _VDOC["data"]
        if not data or not data.get("presets"):
            self.report({'ERROR'}, "No presets loaded.")
            return {'CANCELLED'}
        try:
            idx = int(props.preset_enum)
        except (ValueError, TypeError):
            idx = -1
        presets = data["presets"]
        if idx < 0 or idx >= len(presets):
            self.report({'ERROR'}, "Invalid preset index.")
            return {'CANCELLED'}
        name = presets[idx].get("name", "?")
        presets.pop(idx)
        _save_values_file()
        # Adjust selection
        if presets:
            props.preset_enum = str(min(idx, len(presets) - 1))
        self.report({'INFO'}, "Deleted preset '%s'." % name)
        return {'FINISHED'}


class BAVI_OT_values_reset(Operator):
    bl_idname = "bavi.values_reset"
    bl_label = "Reset All"
    bl_options = {'REGISTER', 'UNDO'}
    bl_description = "Set all shape-key values on the object to 0"

    def execute(self, context):
        props = context.scene.bavi_import
        obj = props.values_object
        if obj is None or obj.type != 'MESH' or obj.data.shape_keys is None:
            self.report({'ERROR'}, "Pick a mesh with shape keys.")
            return {'CANCELLED'}
        kbs = obj.data.shape_keys.key_blocks
        n = 0
        for kb in kbs:
            if kb != kbs[0]:
                kb.value = 0.0
                n += 1
        self.report({'INFO'}, "Reset %d shape key(s) to 0." % n)
        return {'FINISHED'}


# ──────────────────────────────────────────────────────────────────────────
# SECTION 7 · Properties + Panel
# ──────────────────────────────────────────────────────────────────────────
def _target_poll(self, obj):
    return obj.type == 'MESH'


class BaviImportProps(PropertyGroup):
    show_help: BoolProperty(name="About", default=False,
                            description="Show the note on how Unity .mesh assets are stored")
    filepath: StringProperty(name="File", subtype='FILE_PATH', description="Bavi export .json manifest")
    mesh_enum: EnumProperty(name="Mesh", items=_mesh_items)
    standalone_align: BoolProperty(name="Align by name", default=False,
                                   description="On a standalone import, align the mesh onto the scene object "
                                               "with the exact same name; if there's no unique match, skip it")
    target_object: PointerProperty(
        name="Target", type=bpy.types.Object, poll=_target_poll,
        description="The Blender mesh to receive the shapes/weights")
    match_mode: EnumProperty(
        name="Match",
        items=[
            ('NEAREST', "Position", "Nearest source vertex in world space — exact once aligned (default)"),
            ('UV', "UV", "Match by UV (use only when UVs are clean / unstacked)"),
            ('VERTEX_ORDER', "Vertex Order", "1:1 by index (identical export only)"),
        ],
        default='NEAREST',
    )
    tolerance: FloatProperty(name="Tolerance", default=0.0001, min=0.0, precision=5,
                             description="Max world distance for a Position match (auto-seeded from the alignment residual)")
    apply_shapes: BoolProperty(name="Shapes", default=True)
    apply_weights: BoolProperty(name="Weights", default=True)
    overwrite_shapes: BoolProperty(name="Overwrite Shapes", default=False,
                                   description="When ON, replace target shape keys that have the same name; "
                                               "when OFF (default), skip them — never creates .001 duplicates. "
                                               "Vertex groups are always merged/overwritten regardless.")
    cleanup_source: BoolProperty(name="Remove Source After Transfer", default=True,
                                 description="Delete the aligned source object(s) once the transfer completes, "
                                             "and remove the 'BAVI Transfer' collection when it's empty")
    match_scale: BoolProperty(name="Match Scale", default=True,
                              description="Solve a uniform scale during alignment (handles cm/m unit mismatches)")
    icp_refine: BoolProperty(name="Refine", default=True,
                             description="Fine-tune the alignment after the coarse fit (handles rotations that are not along an axis)")
    snap_exact: BoolProperty(name="Snap Exact", default=True,
                             description="Prefer an exact axis-aligned rotation + clean scale when the target is an FBX/import of the same asset; falls back to free fit otherwise")
    align_status: StringProperty(name="Status", default="")

    # Shape-values preset properties
    values_filepath: StringProperty(name="Values File", subtype='FILE_PATH',
                                    description="Path to a .bsvalues.json preset file")
    values_object: PointerProperty(name="Object", type=bpy.types.Object, poll=_target_poll,
                                   description="Mesh object whose shape-key values to export / import")
    preset_enum: EnumProperty(name="Preset", items=_preset_items)
    values_preset_name: StringProperty(name="Name", default="",
                                       description="Name for the new preset (blank = timestamp)")
    values_include_zeros: BoolProperty(name="Include zeros", default=False,
                                       description="Include shape keys with value 0")


class BAVI_PT_panel(Panel):
    bl_label = "Bavi Import"
    bl_idname = "BAVI_PT_panel"
    bl_space_type = 'VIEW_3D'
    bl_region_type = 'UI'
    bl_category = "Bavi"

    def draw(self, context):
        layout = self.layout
        props = context.scene.bavi_import

        # About / disclaimer (collapsible)
        box = layout.box()
        box.prop(props, "show_help", text="About this tool",
                 icon='TRIA_DOWN' if props.show_help else 'TRIA_RIGHT', emboss=False)
        if props.show_help:
            col = box.column(align=True)
            col.scale_y = 0.8
            for ln in ("Unity .mesh assets store render vertices —",
                       "split at seams/hard edges and triangulated —",
                       "so the imported mesh has a broken vertex order",
                       "and no quads. The Transfer copies positions onto",
                       "your original quad-face mesh; a standalone Import",
                       "is the raw .mesh as-is (for inspection)."):
                col.label(text=ln)

        box = layout.box()
        box.label(text="1 · Source", icon='IMPORT')
        box.prop(props, "filepath", text="")
        row = box.row(align=True)
        row.operator("bavi.load", icon='IMPORT')
        row.operator("bavi.reload", icon='FILE_REFRESH')
        if _DOC["data"]:
            box.prop(props, "mesh_enum")
            row = box.row(align=True)
            row.operator("bavi.import_standalone", icon='MESH_DATA')
            row.prop(props, "standalone_align", toggle=True)

        box = layout.box()
        box.label(text="2 · Target", icon='OBJECT_DATA')
        box.prop(props, "target_object", text="")

        box = layout.box()
        box.label(text="3 · Align", icon='AUTOMERGE_ON')
        row = box.row(align=True)
        row.prop(props, "match_scale", toggle=True)
        row.prop(props, "icp_refine", toggle=True)
        row.prop(props, "snap_exact", toggle=True)
        box.operator("bavi.build_align", icon='AUTOMERGE_ON')
        if props.align_status:
            box.label(text=props.align_status, icon='INFO')
        row = box.row(align=True)
        row.operator("bavi.realign", icon='FILE_REFRESH')
        row.operator("bavi.unlock", icon='UNLOCKED')

        box = layout.box()
        box.label(text="4 · Transfer", icon='MOD_DATA_TRANSFER')
        box.prop(props, "match_mode")
        if props.match_mode == 'NEAREST':
            box.prop(props, "tolerance")
        row = box.row(align=True)
        row.prop(props, "apply_shapes", toggle=True)
        row.prop(props, "apply_weights", toggle=True)
        box.prop(props, "overwrite_shapes")
        box.prop(props, "cleanup_source")
        box.separator()
        box.operator("bavi.transfer", text="Transfer (single)", icon='MOD_DATA_TRANSFER')
        if _DOC["data"]:
            box.operator("bavi.batch_by_name", text="Match & Transfer All by Name", icon='OUTLINER')

        # ── 5 · Shape Values ──
        box = layout.box()
        box.label(text="5 · Shape Values", icon='SHAPEKEY_DATA')
        box.prop(props, "values_object", text="")
        box.prop(props, "values_filepath", text="")
        row = box.row(align=True)
        row.operator("bavi.values_load", icon='IMPORT')

        has_presets = _VDOC["data"] is not None and len(_VDOC["data"].get("presets", [])) > 0
        if has_presets:
            row2 = box.row(align=True)
            row2.operator("bavi.values_cycle", text="", icon='TRIA_LEFT').direction = -1
            row2.prop(props, "preset_enum", text="")
            row2.operator("bavi.values_cycle", text="", icon='TRIA_RIGHT').direction = 1
            row3 = box.row(align=True)
            row3.operator("bavi.values_apply", icon='CHECKMARK')
            row3.operator("bavi.values_delete", text="", icon='TRASH')

        box.separator()
        box.prop(props, "values_preset_name")
        box.prop(props, "values_include_zeros")
        row4 = box.row(align=True)
        row4.operator("bavi.values_export", icon='EXPORT')
        row4.operator("bavi.values_reset", icon='LOOP_BACK')


_CLASSES = (BaviImportProps, BAVI_OT_load, BAVI_OT_reload, BAVI_OT_import_standalone,
            BAVI_OT_build_align, BAVI_OT_realign, BAVI_OT_unlock, BAVI_OT_transfer,
            BAVI_OT_batch_by_name,
            BAVI_OT_values_load, BAVI_OT_values_export, BAVI_OT_values_apply,
            BAVI_OT_values_cycle, BAVI_OT_values_delete, BAVI_OT_values_reset,
            BAVI_PT_panel)


def register():
    for c in _CLASSES:
        bpy.utils.register_class(c)
    bpy.types.Scene.bavi_import = PointerProperty(type=BaviImportProps)


def unregister():
    del bpy.types.Scene.bavi_import
    for c in reversed(_CLASSES):
        bpy.utils.unregister_class(c)


if __name__ == "__main__":
    register()
