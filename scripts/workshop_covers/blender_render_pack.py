"""Headless Blender EEVEE studio renderer for CW 2.5 COD: Infinite Warfare covers.

Invoked by generate_covers.py:
  blender --background --factory-startup --python-exit-code 1 \
      --python blender_render_pack.py -- --job job.json
"""
from __future__ import annotations

import argparse
import json
import math
import os
import re
import sys
from pathlib import Path

import bmesh
import bpy
from mathutils import Euler, Matrix, Vector


HIDE_NAME_PATTERNS = (
    "cosmetic_suctioncup",
    "stencil_outline",
    "transparent_invisible",
    "reticle",
    "muzzleflash",
    "camo_preview",
    "strap",
    "sling",
    "charm",
    "laser_beam",
    "_miss_",
    "missile",
)

STRAY_BONE_SUBSTRINGS = (
    "strap",
    "sling",
    "cosmetic",
    "suctioncup",
    "loose_round",
    "b_loader",
    "speedloader",
    "missile",
    "rocket",
    "spent",
)

STRAY_BONE_REGEXES = (
    re.compile(r"^j_bullet\d*($|_)"),
    re.compile(r"^j_shell\d*$"),
)

GLASS_NAME_PATTERNS = (
    "_trans",
    "lense",
    "lens",
    "glass",
    "optic_glass",
)


def register_cast_addon(repo_root: Path) -> None:
    candidates = [
        repo_root / "third_party" / "cast" / "blender",
        repo_root / "BlenderPlugin",
    ]
    addon_root = next((p for p in candidates if (p / "io_scene_cast" / "__init__.py").is_file()), None)
    if addon_root is None:
        raise FileNotFoundError("Bundled third_party/cast/blender/io_scene_cast not found")
    if str(addon_root) not in sys.path:
        sys.path.insert(0, str(addon_root))
    import io_scene_cast
    io_scene_cast.register()


def configure_eevee_studio(scene: bpy.types.Scene, resolution: int, samples: int) -> None:
    scene.render.engine = "BLENDER_EEVEE"
    scene.render.resolution_x = resolution
    scene.render.resolution_y = resolution
    scene.render.resolution_percentage = 100
    scene.render.film_transparent = True
    scene.render.image_settings.file_format = "PNG"
    scene.render.image_settings.color_mode = "RGBA"
    scene.render.image_settings.color_depth = "8"
    scene.render.image_settings.compression = 15

    if hasattr(scene, "eevee"):
        if hasattr(scene.eevee, "taa_render_samples"):
            scene.eevee.taa_render_samples = samples
        if hasattr(scene.eevee, "use_raytracing"):
            scene.eevee.use_raytracing = True
        if hasattr(scene.eevee, "use_shadows"):
            scene.eevee.use_shadows = True

    scene.view_settings.view_transform = "AgX"
    for look_name in ("AgX - Punchy", "AgX - High Contrast", "AgX - Medium High Contrast", "None"):
        try:
            scene.view_settings.look = look_name
            break
        except TypeError:
            continue
    scene.view_settings.exposure = -0.35
    scene.view_settings.gamma = 1.0

    # Procedural dark studio reflection environment:
    # Keep diffuse ambient near-black so shadows stay rich & deep (no milky/washed-out gray),
    # while glossy rays see a crisp overhead studio reflection strip for metallic highlights.
    world = bpy.data.worlds.new("GunsmithStudioWorld")
    scene.world = world
    nodes = world.node_tree.nodes
    links = world.node_tree.links
    nodes.clear()

    light_path = nodes.new("ShaderNodeLightPath")
    tex_coord = nodes.new("ShaderNodeTexCoord")
    sep_xyz = nodes.new("ShaderNodeSeparateXYZ")
    ramp = nodes.new("ShaderNodeValToRGB")
    ramp.color_ramp.interpolation = "LINEAR"
    elems = ramp.color_ramp.elements
    elems[0].position = 0.0
    elems[0].color = (0.015, 0.018, 0.022, 1.0)
    elems[1].position = 0.62
    elems[1].color = (0.04, 0.045, 0.055, 1.0)
    e2 = ramp.color_ramp.elements.new(0.80)
    e2.color = (0.80, 0.86, 0.94, 1.0)
    e3 = ramp.color_ramp.elements.new(0.94)
    e3.color = (0.10, 0.12, 0.15, 1.0)

    bg_diffuse = nodes.new("ShaderNodeBackground")
    bg_diffuse.inputs["Color"].default_value = (0.02, 0.024, 0.03, 1.0)
    bg_diffuse.inputs["Strength"].default_value = 0.25

    bg_glossy = nodes.new("ShaderNodeBackground")
    bg_glossy.inputs["Strength"].default_value = 1.0

    mix_shader = nodes.new("ShaderNodeMixShader")
    out = nodes.new("ShaderNodeOutputWorld")

    links.new(tex_coord.outputs["Generated"], sep_xyz.inputs["Vector"])
    links.new(sep_xyz.outputs["Z"], ramp.inputs["Fac"])
    links.new(ramp.outputs["Color"], bg_glossy.inputs["Color"])
    links.new(light_path.outputs["Is Glossy Ray"], mix_shader.inputs["Fac"])
    links.new(bg_diffuse.outputs["Background"], mix_shader.inputs[1])
    links.new(bg_glossy.outputs["Background"], mix_shader.inputs[2])
    links.new(mix_shader.outputs["Shader"], out.inputs["Surface"])


def _load_image_cached(path: Path, colorspace: str) -> bpy.types.Image | None:
    if not path.is_file():
        return None
    img = bpy.data.images.load(str(path), check_existing=True)
    try:
        img.colorspace_settings.name = colorspace
    except Exception:
        pass
    img.alpha_mode = "CHANNEL_PACKED"
    return img


def enhance_iw7_materials(cast_path: Path, meshes: list[bpy.types.Object]) -> None:
    """Wire full IW7 PBR maps (_rgbm, _g, _n, _o) from _materials/<mat_name>/."""
    mat_root = cast_path.parent / "_materials"
    visited = set()

    for obj in meshes:
        for slot in obj.material_slots:
            mat = slot.material
            if mat is None or mat.name in visited:
                continue
            visited.add(mat.name)

            mat_lower = mat.name.lower()
            # Strip Blender numeric suffix like .001 if present
            base_mat_name = mat.name.split(".")[0]
            mat_dir = mat_root / base_mat_name

            nt = mat.node_tree
            if nt is None:
                continue
            nodes = nt.nodes
            links = nt.links

            # Handle glass / lens materials cleanly
            if any(p in mat_lower for p in GLASS_NAME_PATTERNS):
                nodes.clear()
                bsdf = nodes.new("ShaderNodeBsdfPrincipled")
                bsdf.inputs["Base Color"].default_value = (0.04, 0.06, 0.08, 1.0)
                bsdf.inputs["Roughness"].default_value = 0.08
                if "Alpha" in bsdf.inputs:
                    bsdf.inputs["Alpha"].default_value = 0.22
                if "Specular IOR Level" in bsdf.inputs:
                    bsdf.inputs["Specular IOR Level"].default_value = 0.7
                out = nodes.new("ShaderNodeOutputMaterial")
                links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])
                continue

            if not mat_dir.is_dir():
                # Fallback: keep imported albedo, give sane military metallic/roughness defaults
                bsdf = next((n for n in nodes if n.type == "BSDF_PRINCIPLED"), None)
                if bsdf is not None:
                    bsdf.inputs["Roughness"].default_value = 0.42
                    bsdf.inputs["Metallic"].default_value = 0.35
                continue

            rgbm_path = next(mat_dir.glob("*_rgbm.png"), None)
            gloss_path = next(mat_dir.glob("*_g.png"), None)
            norm_path = next(mat_dir.glob("*_n.png"), None)
            ao_path = next(mat_dir.glob("*_o.png"), None)

            if rgbm_path is None:
                continue

            nodes.clear()
            bsdf = nodes.new("ShaderNodeBsdfPrincipled")
            bsdf.location = (250, 0)
            out = nodes.new("ShaderNodeOutputMaterial")
            out.location = (560, 0)
            links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])

            # Albedo (RGB) + Metallic (Alpha) from _rgbm.png
            rgbm_img = _load_image_cached(rgbm_path, "sRGB")
            tex_rgbm = nodes.new("ShaderNodeTexImage")
            tex_rgbm.image = rgbm_img
            tex_rgbm.location = (-520, 260)

            # Separate non-color load for metallic alpha channel so it stays linear
            metal_img = bpy.data.images.load(str(rgbm_path), check_existing=False)
            metal_img.colorspace_settings.name = "Non-Color"
            metal_img.alpha_mode = "CHANNEL_PACKED"
            tex_metal = nodes.new("ShaderNodeTexImage")
            tex_metal.image = metal_img
            tex_metal.location = (-520, -20)

            # Optional AO multiply into Base Color for crisp mechanical crevices
            if ao_path is not None:
                ao_img = _load_image_cached(ao_path, "Non-Color")
                tex_ao = nodes.new("ShaderNodeTexImage")
                tex_ao.image = ao_img
                tex_ao.location = (-520, 520)

                mix_ao = nodes.new("ShaderNodeMix")
                mix_ao.data_type = "RGBA"
                mix_ao.blend_type = "MULTIPLY"
                mix_ao.inputs["Factor"].default_value = 0.82
                mix_ao.location = (-160, 320)
                links.new(tex_rgbm.outputs["Color"], mix_ao.inputs["A"])
                links.new(tex_ao.outputs["Color"], mix_ao.inputs["B"])
                links.new(mix_ao.outputs["Result"], bsdf.inputs["Base Color"])
            else:
                links.new(tex_rgbm.outputs["Color"], bsdf.inputs["Base Color"])

            # Metallic: keep matte polymer deep dark (0.04) while bare metal shines (0.94)
            metal_map = nodes.new("ShaderNodeMapRange")
            metal_map.location = (-160, 20)
            metal_map.inputs["From Min"].default_value = 0.0
            metal_map.inputs["From Max"].default_value = 1.0
            metal_map.inputs["To Min"].default_value = 0.04
            metal_map.inputs["To Max"].default_value = 0.94
            links.new(tex_metal.outputs["Alpha"], metal_map.inputs["Value"])
            links.new(metal_map.outputs["Result"], bsdf.inputs["Metallic"])

            # Specular IOR level for crisp bevel highlights
            if "Specular IOR Level" in bsdf.inputs:
                bsdf.inputs["Specular IOR Level"].default_value = 0.58

            # Gloss -> Roughness (invert & clamp to realistic high-contrast range)
            if gloss_path is not None:
                gloss_img = _load_image_cached(gloss_path, "Non-Color")
                tex_gloss = nodes.new("ShaderNodeTexImage")
                tex_gloss.image = gloss_img
                tex_gloss.location = (-520, -300)

                rough_map = nodes.new("ShaderNodeMapRange")
                rough_map.location = (-160, -260)
                rough_map.clamp = True
                rough_map.inputs["From Min"].default_value = 0.0
                rough_map.inputs["From Max"].default_value = 1.0
                # Gloss 0 -> Roughness 0.80, Gloss 1 -> Roughness 0.14
                rough_map.inputs["To Min"].default_value = 0.80
                rough_map.inputs["To Max"].default_value = 0.14
                links.new(tex_gloss.outputs["Color"], rough_map.inputs["Value"])
                links.new(rough_map.outputs["Result"], bsdf.inputs["Roughness"])
            else:
                bsdf.inputs["Roughness"].default_value = 0.42

            # Normal map
            if norm_path is not None:
                norm_img = _load_image_cached(norm_path, "Non-Color")
                tex_norm = nodes.new("ShaderNodeTexImage")
                tex_norm.image = norm_img
                tex_norm.location = (-520, -580)

                norm_node = nodes.new("ShaderNodeNormalMap")
                norm_node.location = (-140, -540)
                norm_node.inputs["Strength"].default_value = 1.0
                links.new(tex_norm.outputs["Color"], norm_node.inputs["Color"])
                links.new(norm_node.outputs["Normal"], bsdf.inputs["Normal"])


def filter_weapon_meshes(meshes: list[bpy.types.Object]) -> list[bpy.types.Object]:
    """Hide helper/cosmetic/invisible meshes and dangling stowed attachment meshes."""
    candidates = []
    for obj in meshes:
        name_l = obj.name.lower()
        mat_names = " ".join((s.material.name.lower() if s.material else "") for s in obj.material_slots)
        combined = f"{name_l} {mat_names}"
        if any(p in combined for p in HIDE_NAME_PATTERNS):
            obj.hide_render = True
            obj.hide_viewport = True
            continue
        candidates.append(obj)

    if not candidates:
        return meshes

    # Find core weapon Z range from the largest meshes (receiver/body)
    by_verts = sorted(candidates, key=lambda o: len(o.data.vertices), reverse=True)
    core = by_verts[: max(1, min(4, len(by_verts)))]
    core_zs = []
    for o in core:
        for b in o.bound_box:
            core_zs.append((o.matrix_world @ Vector(b)).z)
    core_min_z = min(core_zs)
    core_max_z = max(core_zs)
    core_h = max(core_max_z - core_min_z, 10.0)

    kept = []
    for obj in candidates:
        pts = [obj.matrix_world @ Vector(b) for b in obj.bound_box]
        min_z = min(p.z for p in pts)
        max_z = max(p.z for p in pts)
        # Hide outlier stowed/hanging strap meshes extending far below the core weapon
        if min_z < core_min_z - core_h * 1.4 and len(obj.data.vertices) < len(core[0].data.vertices):
            obj.hide_render = True
            obj.hide_viewport = True
            continue
        kept.append(obj)

    return kept or candidates


def _is_stray_bone_name(name: str) -> bool:
    low = name.lower()
    if any(sub in low for sub in STRAY_BONE_SUBSTRINGS):
        return True
    return any(rx.search(low) for rx in STRAY_BONE_REGEXES)


def clean_stray_geometry(meshes: list[bpy.types.Object]) -> list[bpy.types.Object]:
    """Remove bind-pose straps/slings/loose ammo/speedloaders/missiles and floating detached islands."""
    # Pass 1: Delete vertices predominantly weighted to stray helper/strap/ammo bones
    non_empty: list[bpy.types.Object] = []
    for obj in meshes:
        if obj.type != "MESH" or not obj.data.vertices:
            continue
        bad_vg = {vg.index for vg in obj.vertex_groups if _is_stray_bone_name(vg.name)}
        if bad_vg:
            bad_vert_indices = set()
            for v in obj.data.vertices:
                if not v.groups:
                    continue
                dominant = max(v.groups, key=lambda g: g.weight)
                if dominant.group in bad_vg and dominant.weight >= 0.25:
                    bad_vert_indices.add(v.index)
            if bad_vert_indices:
                bm = bmesh.new()
                bm.from_mesh(obj.data)
                bm.verts.ensure_lookup_table()
                to_del = [bm.verts[i] for i in bad_vert_indices if i < len(bm.verts)]
                if to_del:
                    bmesh.ops.delete(bm, geom=to_del, context="VERTS")
                    bm.to_mesh(obj.data)
                    obj.data.update()
                bm.free()

        if len(obj.data.vertices) == 0:
            obj.hide_render = True
            obj.hide_viewport = True
        else:
            non_empty.append(obj)

    if not non_empty:
        return meshes

    # Pass 2: Find core weapon bounding box from the largest meshes, then prune small floating islands
    # parked in empty air (e.g., spare magazines/missiles/bullets outside the weapon body).
    total_verts = sum(len(o.data.vertices) for o in non_empty)
    by_verts = sorted(non_empty, key=lambda o: len(o.data.vertices), reverse=True)
    core_objs = by_verts[: max(1, min(3, len(by_verts)))]

    core_min = Vector((1e9, 1e9, 1e9))
    core_max = Vector((-1e9, -1e9, -1e9))
    for obj in core_objs:
        mat = obj.matrix_world
        # Use 2nd-98th percentile per axis so a single floating island inside a core mesh doesn't skew core bounds
        xs, ys, zs = [], [], []
        step = max(1, len(obj.data.vertices) // 1000)
        for i in range(0, len(obj.data.vertices), step):
            p = mat @ obj.data.vertices[i].co
            xs.append(p.x)
            ys.append(p.y)
            zs.append(p.z)
        if not xs:
            continue
        xs.sort()
        ys.sort()
        zs.sort()
        lo = int(len(xs) * 0.02)
        hi = max(lo, int(len(xs) * 0.98) - 1)
        core_min.x = min(core_min.x, xs[lo])
        core_min.y = min(core_min.y, ys[lo])
        core_min.z = min(core_min.z, zs[lo])
        core_max.x = max(core_max.x, xs[hi])
        core_max.y = max(core_max.y, ys[hi])
        core_max.z = max(core_max.z, zs[hi])

    margin = 1.0
    exp_min = core_min - Vector((margin, margin, margin))
    exp_max = core_max + Vector((margin, margin, margin))

    final_kept: list[bpy.types.Object] = []
    for obj in non_empty:
        bm = bmesh.new()
        bm.from_mesh(obj.data)
        mat = obj.matrix_world

        visited = set()
        del_verts = []
        for v in bm.verts:
            if v in visited:
                continue
            stack = [v]
            island = []
            visited.add(v)
            while stack:
                cur = stack.pop()
                island.append(cur)
                for e in cur.link_edges:
                    nxt = e.other_vert(cur)
                    if nxt not in visited:
                        visited.add(nxt)
                        stack.append(nxt)

            # Prune disconnected floating islands that lie completely outside the core weapon box
            if len(island) < total_verts * 0.22:
                imin = Vector((1e9, 1e9, 1e9))
                imax = Vector((-1e9, -1e9, -1e9))
                for iv in island:
                    p = mat @ iv.co
                    imin.x = min(imin.x, p.x)
                    imin.y = min(imin.y, p.y)
                    imin.z = min(imin.z, p.z)
                    imax.x = max(imax.x, p.x)
                    imax.y = max(imax.y, p.y)
                    imax.z = max(imax.z, p.z)
                overlaps = (
                    imax.x >= exp_min.x and imin.x <= exp_max.x
                    and imax.y >= exp_min.y and imin.y <= exp_max.y
                    and imax.z >= exp_min.z and imin.z <= exp_max.z
                )
                if not overlaps:
                    del_verts.extend(island)

        if del_verts:
            bmesh.ops.delete(bm, geom=del_verts, context="VERTS")
            bm.to_mesh(obj.data)
            obj.data.update()
        bm.free()

        if len(obj.data.vertices) == 0:
            obj.hide_render = True
            obj.hide_viewport = True
        else:
            final_kept.append(obj)

    return final_kept or non_empty


def compute_mesh_bounds(meshes: list[bpy.types.Object]) -> tuple[Vector, Vector, list[Vector]]:
    """Compute world-space bounding box and sampled vertices across visible meshes."""
    depsgraph = bpy.context.evaluated_depsgraph_get()
    all_pts: list[Vector] = []
    bmin = Vector((1e9, 1e9, 1e9))
    bmax = Vector((-1e9, -1e9, -1e9))

    for obj in meshes:
        eval_obj = obj.evaluated_get(depsgraph)
        me = eval_obj.to_mesh()
        mat = eval_obj.matrix_world
        step = max(1, len(me.vertices) // 600)
        for i in range(0, len(me.vertices), step):
            p = mat @ me.vertices[i].co
            all_pts.append(p)
            bmin.x = min(bmin.x, p.x)
            bmin.y = min(bmin.y, p.y)
            bmin.z = min(bmin.z, p.z)
            bmax.x = max(bmax.x, p.x)
            bmax.y = max(bmax.y, p.y)
            bmax.z = max(bmax.z, p.z)
        eval_obj.to_mesh_clear()

    return bmin, bmax, all_pts


def setup_studio_lights(scene: bpy.types.Scene, scale: float) -> list[bpy.types.Object]:
    """Create a 3-point minimalist Gunsmith studio lighting rig scaled to weapon size."""
    lights = []

    def add_area(name: str, loc: tuple[float, float, float], target: Vector,
                 energy: float, size_x: float, size_y: float, color: tuple[float, float, float],
                 spread_deg: float = 85.0) -> bpy.types.Object:
        ldata = bpy.data.lights.new(name=name, type="AREA")
        ldata.shape = "RECTANGLE"
        ldata.size = size_x * scale
        ldata.size_y = size_y * scale
        ldata.energy = energy * (scale ** 2)
        ldata.color = color
        if hasattr(ldata, "spread"):
            ldata.spread = math.radians(spread_deg)
        lobj = bpy.data.objects.new(name=name, object_data=ldata)
        scene.collection.objects.link(lobj)
        lobj.location = Vector(loc) * scale
        direction = target - lobj.location
        lobj.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()
        lights.append(lobj)
        return lobj

    origin = Vector((0.0, 0.0, 0.0))

    # 1. Directional Key Light: sculpting receiver bevels with strong contrast (no flat front wash)
    add_area(
        "KeyLight",
        loc=(-1.05, -1.45, 1.05),
        target=origin,
        energy=115.0,
        size_x=1.2,
        size_y=0.75,
        color=(1.0, 0.98, 0.96),
        spread_deg=75.0,
    )

    # 2. Top-Back Rim Strip: razor-sharp highlight carving the top rail, sights & barrel
    add_area(
        "TopRimLight",
        loc=(0.15, 0.85, 1.30),
        target=origin,
        energy=260.0,
        size_x=2.2,
        size_y=0.18,
        color=(0.88, 0.94, 1.0),
        spread_deg=65.0,
    )

    # 3. Very Restrained Cool Fill: keeps shadows deep & moody while preserving silhouette readability
    add_area(
        "FillLight",
        loc=(1.30, -1.20, -0.35),
        target=origin,
        energy=18.0,
        size_x=1.2,
        size_y=0.7,
        color=(0.82, 0.88, 1.0),
        spread_deg=90.0,
    )

    return lights


def create_camera(scene: bpy.types.Scene, focal_mm: float = 68.0) -> bpy.types.Object:
    cam_data = bpy.data.cameras.new("StudioCam")
    cam_data.lens = focal_mm
    cam_data.sensor_width = 36.0
    cam_data.clip_start = 0.05
    cam_data.clip_end = 10000.0
    cam_obj = bpy.data.objects.new("StudioCam", cam_data)
    scene.collection.objects.link(cam_obj)
    scene.camera = cam_obj
    return cam_obj


def frame_camera_to_points(
    cam_obj: bpy.types.Object,
    pts: list[Vector],
    target_width_fill: float = 0.80,
    target_height_fill: float = 0.62,
    vertical_bias: float = 0.035,
) -> float:
    """Position camera on -Y looking toward +Y so weapon fills target_width_fill of square frame."""
    cam_data = cam_obj.data
    fov_h = 2.0 * math.atan(cam_data.sensor_width / (2.0 * cam_data.lens))
    tan_half = math.tan(fov_h / 2.0)

    # Slight hero elevation (+8 deg pitch) for authentic 3/4 Gunsmith volume
    pitch = math.radians(8.0)
    # Initial guess based on max extent
    max_x = max(abs(p.x) for p in pts)
    max_z = max(abs(p.z) for p in pts)
    dist = max(max_x / (tan_half * target_width_fill), max_z / (tan_half * target_height_fill), 1.0) * 1.2

    # Iterative exact perspective fit (3 iterations converge to <0.1% error)
    for _ in range(4):
        cam_pos = Vector((0.0, -dist * math.cos(pitch), dist * math.sin(pitch)))
        look_target = Vector((0.0, 0.0, -dist * tan_half * 2.0 * vertical_bias))
        rot_quat = (look_target - cam_pos).to_track_quat("-Z", "Y")
        cam_obj.location = cam_pos
        cam_obj.rotation_euler = rot_quat.to_euler()
        bpy.context.view_layer.update()

        cam_inv = cam_obj.matrix_world.inverted()
        ndc_xs = []
        ndc_zs = []
        for p in pts:
            pc = cam_inv @ p
            depth = -pc.z
            if depth <= 0.01:
                continue
            ndc_xs.append(pc.x / (depth * tan_half))
            ndc_zs.append(pc.y / (depth * tan_half))
        span_x = (max(ndc_xs) - min(ndc_xs)) * 0.5  # fraction of frame width
        span_y = (max(ndc_zs) - min(ndc_zs)) * 0.5  # fraction of frame height
        scale_factor = max(span_x / target_width_fill, span_y / target_height_fill)
        dist *= scale_factor

    # Final horizontal/vertical centering refinement
    cam_inv = cam_obj.matrix_world.inverted()
    ndc_xs, ndc_ys = [], []
    for p in pts:
        pc = cam_inv @ p
        depth = -pc.z
        if depth > 0.01:
            ndc_xs.append(pc.x / (depth * tan_half))
            ndc_ys.append(pc.y / (depth * tan_half))
    cx = 0.5 * (min(ndc_xs) + max(ndc_xs))
    cy = 0.5 * (min(ndc_ys) + max(ndc_ys))
    # Nudge camera along its right/up axes so weapon is dead-center horizontally & slightly high vertically
    world_offset = cam_obj.matrix_world.to_3x3() @ Vector((cx * dist * tan_half, (cy - vertical_bias * 2.0) * dist * tan_half, 0.0))
    cam_obj.location += world_offset
    bpy.context.view_layer.update()
    return dist


def import_and_prepare_weapon(cast_path: Path) -> tuple[bpy.types.Object, list[bpy.types.Object], float]:
    """Import a .cast weapon, enhance PBR materials, hide junk meshes, and center in a pivot."""
    bpy.ops.wm.read_factory_settings(use_empty=True)
    res = bpy.ops.import_scene.cast(
        filepath=str(cast_path),
        import_merge=False,
        import_reset=True,
        import_ik=False,
        import_constraints=False,
        import_skin=True,
    )
    if "FINISHED" not in res:
        raise RuntimeError(f"Failed to import CAST: {cast_path}")

    all_meshes = [o for o in bpy.context.scene.objects if o.type == "MESH"]
    armatures = [o for o in bpy.context.scene.objects if o.type == "ARMATURE"]
    if not all_meshes:
        raise RuntimeError(f"No meshes found in CAST: {cast_path}")

    visible_meshes = filter_weapon_meshes(all_meshes)
    visible_meshes = clean_stray_geometry(visible_meshes)
    enhance_iw7_materials(cast_path, visible_meshes)

    bmin, bmax, _ = compute_mesh_bounds(visible_meshes)
    center = (bmin + bmax) * 0.5
    size = bmax - bmin
    max_dim = max(size.x, size.y, size.z, 1.0)

    # Create a clean turntable pivot at origin and parent top-level imported objects to it
    pivot = bpy.data.objects.new("WeaponPivot", None)
    bpy.context.scene.collection.objects.link(pivot)
    pivot.location = Vector((0.0, 0.0, 0.0))

    top_objs = [o for o in [*armatures, *all_meshes] if o.parent is None]
    for obj in top_objs:
        obj.parent = pivot
        obj.matrix_parent_inverse = Matrix.Identity(4)
        obj.location -= center

    # If the weapon's longest axis is Y instead of X, rotate 90 deg around Z so it sits horizontally
    if size.y > size.x * 1.15:
        for obj in top_objs:
            obj.rotation_euler.z += math.pi / 2.0

    bpy.context.view_layer.update()
    return pivot, visible_meshes, max_dim


def render_showcase_job(job: dict, repo_root: Path) -> None:
    register_cast_addon(repo_root)
    out_dir = Path(job["frames_dir"])
    out_dir.mkdir(parents=True, exist_ok=True)

    resolution = int(job["resolution"])
    samples = int(job.get("eevee_samples", 32))
    frames_per_weapon = int(job["frames_per_weapon"])
    turn_deg = float(job.get("turn_degrees", 11.0))
    base_yaw_deg = float(job.get("base_yaw_degrees", -20.0))
    # Dynamic subtle diagonal tilt (~9 deg) so rifles don't look stiffly horizontal
    base_roll_deg = float(job.get("base_roll_degrees", -9.0))

    frame_idx = 0
    for w_idx, weapon in enumerate(job["weapons"]):
        cast_path = Path(weapon["cast"])
        print(f"[Blender] ({w_idx+1}/{len(job['weapons'])}) Importing {weapon['name']}: {cast_path}")
        pivot, visible_meshes, max_dim = import_and_prepare_weapon(cast_path)
        scene = bpy.context.scene
        configure_eevee_studio(scene, resolution, samples)
        setup_studio_lights(scene, scale=max_dim * 0.75)
        cam_obj = create_camera(scene, focal_mm=68.0)

        # Frame at mid-sweep angle
        pivot.rotation_euler = Euler((0.0, math.radians(base_roll_deg), math.radians(base_yaw_deg)), "XYZ")
        bpy.context.view_layer.update()
        _, _, pts = compute_mesh_bounds(visible_meshes)
        frame_camera_to_points(cam_obj, pts, target_width_fill=0.87, target_height_fill=0.60, vertical_bias=-0.01)

        # Sweep smoothly across turn_deg
        for i in range(frames_per_weapon):
            t = i / max(1, frames_per_weapon - 1) if frames_per_weapon > 1 else 0.5
            # Smooth slight ease-in-out
            yaw_deg = base_yaw_deg + (t - 0.5) * turn_deg
            pivot.rotation_euler = Euler((0.0, math.radians(base_roll_deg), math.radians(yaw_deg)), "XYZ")
            bpy.context.view_layer.update()

            frame_path = out_dir / f"frame_{frame_idx:04d}.png"
            scene.render.filepath = str(frame_path)
            bpy.ops.render.render(write_still=True)
            frame_idx += 1


def render_inspect_job(job: dict, repo_root: Path) -> None:
    register_cast_addon(repo_root)
    out_dir = Path(job["frames_dir"])
    out_dir.mkdir(parents=True, exist_ok=True)

    resolution = int(job["resolution"])
    samples = int(job.get("eevee_samples", 32))
    total_frames = int(job["total_frames"])
    weapon = job["weapons"][0]
    cast_path = Path(weapon["cast"])
    anim_path = Path(weapon["inspect_anim"])

    print(f"[Blender] Inspect mode: {weapon['name']} ({cast_path}) + anim ({anim_path})")
    pivot, visible_meshes, max_dim = import_and_prepare_weapon(cast_path)
    scene = bpy.context.scene

    # Import animation onto the armature
    armatures = [o for o in scene.objects if o.type == "ARMATURE"]
    if armatures and anim_path.is_file():
        bpy.ops.object.select_all(action="DESELECT")
        armatures[0].select_set(True)
        bpy.context.view_layer.objects.active = armatures[0]
        bpy.ops.import_scene.cast(
            filepath=str(anim_path),
            import_merge=True,
            import_reset=False,
            import_ik=False,
            import_constraints=False,
            import_skin=False,
        )

    configure_eevee_studio(scene, resolution, samples)
    setup_studio_lights(scene, scale=max_dim * 0.75)
    cam_obj = create_camera(scene, focal_mm=65.0)

    pivot.rotation_euler = Euler((0.0, math.radians(2.0), math.radians(-16.0)), "XYZ")
    bpy.context.view_layer.update()
    _, _, pts = compute_mesh_bounds(visible_meshes)
    frame_camera_to_points(cam_obj, pts, target_width_fill=0.76, target_height_fill=0.58, vertical_bias=0.04)

    anim_start = scene.frame_start
    anim_end = max(scene.frame_end, anim_start + 1)
    # Sample the middle 75% of the animation (most dynamic reload/inspect motion)
    seg_start = anim_start + (anim_end - anim_start) * 0.12
    seg_end = anim_start + (anim_end - anim_start) * 0.88

    for i in range(total_frames):
        t = i / max(1, total_frames - 1)
        f = seg_start + t * (seg_end - seg_start)
        scene.frame_set(int(round(f)))
        bpy.context.view_layer.update()
        frame_path = out_dir / f"frame_{i:04d}.png"
        scene.render.filepath = str(frame_path)
        bpy.ops.render.render(write_still=True)


def main() -> None:
    argv = sys.argv[sys.argv.index("--") + 1 :] if "--" in sys.argv else []
    parser = argparse.ArgumentParser()
    parser.add_argument("--job", type=Path, required=True)
    args = parser.parse_args(argv)

    job = json.loads(args.job.read_text(encoding="utf-8"))
    repo_root = Path(job["repo_root"]).resolve()

    if job.get("mode") == "inspect":
        render_inspect_job(job, repo_root)
    else:
        render_showcase_job(job, repo_root)


if __name__ == "__main__":
    main()
