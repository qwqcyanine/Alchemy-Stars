"""Batch GIF cover generator for Steam Workshop [CW 2.5] COD: Infinite Warfare packs.

Pipeline:
  1. Headless Blender EEVEE studio render of weapon .cast models (with full IW7 PBR maps).
  2. Minimalist COD Gunsmith compositing (dark charcoal studio gradient, subtle ground shadow,
     restrained top-left CW 2.5 tag + bottom-center category title).
  3. FFmpeg 2-pass palette GIF encoding with automatic step-down optimization until < 980 KB.
  4. Saves 512x512 static PNG first frame + prints summary table.

Examples:
  python scripts/workshop_covers/generate_covers.py --pack assault_rifles
  python scripts/workshop_covers/generate_covers.py --pack assault_rifles --mode inspect
  python scripts/workshop_covers/generate_covers.py --all
"""
from __future__ import annotations

import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont


SCRIPT_DIR = Path(__file__).resolve().parent
REPO_ROOT = SCRIPT_DIR.parent.parent
BLENDER_SCRIPT = SCRIPT_DIR / "blender_render_pack.py"
DEFAULT_CONFIG = SCRIPT_DIR / "packs_config.json"


def find_ffmpeg() -> str:
    exe = shutil.which("ffmpeg")
    if exe:
        return exe
    try:
        import imageio_ffmpeg
        return imageio_ffmpeg.get_ffmpeg_exe()
    except ImportError as exc:
        raise FileNotFoundError(
            "ffmpeg not found on PATH and imageio-ffmpeg is not installed. "
            "Install ffmpeg or run `pip install imageio-ffmpeg`."
        ) from exc


def find_font(size: int, bold: bool = True) -> ImageFont.FreeTypeFont:
    """Prefer Agency FB Bold (iconic COD condensed tactical font), then fallback to Bahnschrift/Impact."""
    fonts_dir = Path(os.environ.get("WINDIR", r"C:\Windows")) / "Fonts"
    candidates = [
        ("AGENCYB.TTF" if bold else "AGENCYR.TTF", None),
        ("bahnschrift.ttf", "Bold Condensed" if bold else "Condensed"),
        ("impact.ttf", None),
        ("segoeuib.ttf" if bold else "segoeui.ttf", None),
        ("arialbd.ttf" if bold else "arial.ttf", None),
    ]
    for fname, variation in candidates:
        p = fonts_dir / fname
        if p.is_file():
            font = ImageFont.truetype(str(p), size=size)
            if variation and hasattr(font, "set_variation_by_name"):
                try:
                    font.set_variation_by_name(variation)
                except Exception:
                    pass
            return font
    return ImageFont.load_default()


def build_studio_background(size: int, backdrop_path: str | None = None) -> Image.Image:
    """Create a moody atmospheric COD13 armory/battlefield backdrop (never sterile flat gradient)."""
    y = np.linspace(0.0, 1.0, size, dtype=np.float32)[:, None]
    x = np.linspace(-1.0, 1.0, size, dtype=np.float32)[None, :]

    if backdrop_path and Path(backdrop_path).is_file():
        src = Image.open(backdrop_path).convert("RGB")
        # Crop the atmospheric dropship/fog right-center region from IW library_hero.jpg
        sw, sh = src.size
        crop_side = sh
        cx = int(sw * 0.62)
        left = max(0, min(sw - crop_side, cx - crop_side // 2))
        cropped = src.crop((left, 0, left + crop_side, sh)).resize((size, size), Image.Resampling.LANCZOS)
        # Depth-of-field blur so the gun remains razor-sharp in foreground
        blurred = cropped.filter(ImageFilter.GaussianBlur(radius=max(4, size // 56)))
        arr = np.asarray(blurred, dtype=np.float32)

        # Desaturate slightly & grade to dark moody tactical charcoal-olive
        lum = 0.299 * arr[..., 0] + 0.587 * arr[..., 1] + 0.114 * arr[..., 2]
        arr = arr * 0.45 + lum[..., None] * 0.55
        # Darken heavily so the weapon pops, with top & bottom dark bands for logo/title legibility
        arr *= 0.27
        # Slight vignette + bottom darkening
        dist2 = (x * 0.90) ** 2 + ((y - 0.48) * 1.05) ** 2
        vignette = np.clip(1.05 - dist2 * 0.52, 0.35, 1.0)
        top_fade = np.clip(0.55 + y * 2.2, 0.55, 1.0)
        bot_fade = np.clip(0.42 + (1.0 - y) * 2.4, 0.42, 1.0)
        arr *= (vignette * top_fade * bot_fade)[..., None]

        # Subtle cool-charcoal shadow floor
        arr = np.maximum(arr, np.array([10.0, 12.0, 15.0], dtype=np.float32))
        out = np.clip(np.round(arr), 0, 255).astype(np.uint8)
        return Image.fromarray(out, mode="RGB").convert("RGBA")

    # Fallback if no backdrop image is available
    dist2 = (x * 0.85) ** 2 + ((y - 0.50) * 1.15) ** 2
    radial = np.clip(1.0 - dist2 * 0.78, 0.0, 1.0)
    c_dark = np.array([0x0D, 0x0F, 0x12], dtype=np.float32)
    c_mid = np.array([0x1B, 0x1F, 0x26], dtype=np.float32)
    rgb = c_dark[None, None, :] + (c_mid - c_dark)[None, None, :] * radial[:, :, None]
    arr = np.clip(np.round(rgb), 0, 255).astype(np.uint8)
    return Image.fromarray(arr, mode="RGB").convert("RGBA")


def build_ground_shadow(size: int) -> Image.Image:
    """Create a restrained directional shadow behind/beneath the angled weapon."""
    shadow = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    draw = ImageDraw.Draw(shadow)
    cx = size * 0.50
    cy = size * 0.76
    rx = size * 0.36
    ry = size * 0.042
    draw.ellipse((cx - rx, cy - ry, cx + rx, cy + ry), fill=(2, 3, 4, 140))
    return shadow.filter(ImageFilter.GaussianBlur(radius=max(6, int(size * 0.036))))


def _hex_to_rgb(hex_color: str) -> tuple[int, int, int]:
    h = hex_color.lstrip("#")
    return (int(h[0:2], 16), int(h[2:4], 16), int(h[4:6], 16))


def build_typography_overlay(
    size: int,
    badge_text: str,
    title_text: str,
    logo_path: str | None = None,
    accent_color: str = "#F2D400",
) -> Image.Image:
    """Asymmetric COD Workshop layout:
    - Top-left: official CALL OF DUTY: INFINITE WARFARE logo
    - Bottom-left: crisp IW-yellow diagonal corner wedge (like top MW Base covers)
    - Bottom-right: bold Agency FB condensed category title
    """
    overlay = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    draw = ImageDraw.Draw(overlay)
    margin = int(round(size * 0.042))

    # 1. Bottom-left crisp graphic corner wedge in IW signature yellow (no glow)
    wedge_len = int(round(size * 0.25))
    ar, ag, ab = _hex_to_rgb(accent_color)
    draw.polygon(
        [(0, size - wedge_len), (0, size), (wedge_len, size)],
        fill=(ar, ag, ab, 245),
    )

    # 2. Top-left official game logo (CALL OF DUTY: INFINITE WARFARE)
    if logo_path and Path(logo_path).is_file():
        logo = Image.open(logo_path).convert("RGBA")
        bbox = logo.getbbox()
        if bbox:
            logo = logo.crop(bbox)
        target_w = int(round(size * 0.54))
        scale = target_w / max(1, logo.width)
        target_h = int(round(logo.height * scale))
        max_h = int(round(size * 0.16))
        if target_h > max_h:
            scale = max_h / max(1, logo.height)
            target_w = int(round(logo.width * scale))
            target_h = max_h
        logo = logo.resize((target_w, target_h), Image.Resampling.LANCZOS)

        lx = margin
        ly = int(round(size * 0.040))

        # Crisp dark shadow behind logo for legibility over atmospheric backdrop
        alpha_mask = logo.split()[3]
        shadow_layer = Image.new("RGBA", (size, size), (0, 0, 0, 0))
        shadow_rgb = Image.new("RGBA", logo.size, (0, 0, 0, 195))
        shadow_layer.paste(shadow_rgb, (lx + 1, ly + max(2, size // 180)), alpha_mask)
        shadow_layer = shadow_layer.filter(ImageFilter.GaussianBlur(radius=max(2, size // 110)))
        overlay = Image.alpha_composite(overlay, shadow_layer)
        overlay.paste(logo, (lx, ly), logo)
        draw = ImageDraw.Draw(overlay)

    # 3. Optional badge_text (only drawn if non-empty)
    if badge_text and badge_text.strip():
        badge_font_size = max(11, int(round(size * 0.029)))
        badge_font = find_font(badge_font_size, bold=True)
        bbox = draw.textbbox((0, 0), badge_text, font=badge_font)
        tw, th = bbox[2] - bbox[0], bbox[3] - bbox[1]
        pad_x = int(round(size * 0.020))
        pad_y = int(round(size * 0.011))
        rx1 = size - margin
        rx0 = rx1 - tw - pad_x * 2
        ry0 = margin
        ry1 = ry0 + th + pad_y * 2
        draw.rounded_rectangle(
            (rx0, ry0, rx1, ry1),
            radius=max(2, int(round(size * 0.008))),
            fill=(16, 18, 22, 200),
            outline=(255, 255, 255, 42),
            width=1,
        )
        draw.text(
            (rx0 + pad_x - bbox[0], ry0 + pad_y - bbox[1]),
            badge_text,
            font=badge_font,
            fill=(242, 244, 247, 245),
        )

    # 4. Bottom-right bold condensed COD-style title (Agency FB Bold)
    title_font_size = max(24, int(round(size * 0.112)))
    title_font = find_font(title_font_size, bold=True)
    tb = draw.textbbox((0, 0), title_text, font=title_font)
    ttw, tth = tb[2] - tb[0], tb[3] - tb[1]
    # Auto-shrink slightly if title is long so it never collides with bottom-left wedge
    max_title_w = int(round(size * 0.68))
    if ttw > max_title_w:
        title_font_size = max(20, int(round(title_font_size * (max_title_w / ttw))))
        title_font = find_font(title_font_size, bold=True)
        tb = draw.textbbox((0, 0), title_text, font=title_font)
        ttw, tth = tb[2] - tb[0], tb[3] - tb[1]

    tx = size - margin - ttw - tb[0]
    ty = size - int(round(size * 0.044)) - tth - tb[1]

    # Hard crisp shadow (zero neon glow) for Workshop thumbnail pop
    draw.text((tx + 2, ty + 3), title_text, font=title_font, fill=(0, 0, 0, 220))
    draw.text((tx, ty), title_text, font=title_font, fill=(246, 248, 250, 255))

    return overlay


def composite_frames(
    raw_frames_dir: Path,
    comp_frames_dir: Path,
    size: int,
    badge_text: str,
    title_text: str,
    logo_path: str | None = None,
    backdrop_path: str | None = None,
    accent_color: str = "#F2D400",
) -> list[Path]:
    comp_frames_dir.mkdir(parents=True, exist_ok=True)
    bg = build_studio_background(size, backdrop_path=backdrop_path)
    shadow = build_ground_shadow(size)
    base = Image.alpha_composite(bg, shadow)
    typo = build_typography_overlay(
        size,
        badge_text,
        title_text,
        logo_path=logo_path,
        accent_color=accent_color,
    )

    raw_files = sorted(raw_frames_dir.glob("frame_*.png"))
    if not raw_files:
        raise RuntimeError(f"No rendered frames found in {raw_frames_dir}")

    out_files: list[Path] = []
    for raw_path in raw_files:
        fg = Image.open(raw_path).convert("RGBA")
        if fg.size != (size, size):
            fg = fg.resize((size, size), Image.Resampling.LANCZOS)
        frame = Image.alpha_composite(base, fg)
        frame = Image.alpha_composite(frame, typo).convert("RGB")
        out_path = comp_frames_dir / raw_path.name
        frame.save(out_path, format="PNG", optimize=True)
        out_files.append(out_path)
    return out_files


def encode_gif_ffmpeg(
    ffmpeg_exe: str,
    comp_frames_dir: Path,
    out_gif: Path,
    fps: int,
    target_size: int,
    max_colors: int,
    bayer_scale: int,
    tmp_dir: Path,
) -> int:
    palette_path = tmp_dir / f"palette_{target_size}_{max_colors}.png"
    input_pattern = str(comp_frames_dir / "frame_%04d.png")
    scale_filter = f"scale={target_size}:{target_size}:flags=lanczos"

    # Pass 1: palettegen with stats_mode=diff for sharp motion & clean static bg
    cmd_pal = [
        ffmpeg_exe,
        "-y",
        "-loglevel",
        "error",
        "-framerate",
        str(fps),
        "-i",
        input_pattern,
        "-vf",
        f"{scale_filter},palettegen=max_colors={max_colors}:stats_mode=diff:reserve_transparent=0",
        str(palette_path),
    ]
    subprocess.run(cmd_pal, check=True)

    # Pass 2: paletteuse with ordered Bayer dithering
    cmd_gif = [
        ffmpeg_exe,
        "-y",
        "-loglevel",
        "error",
        "-framerate",
        str(fps),
        "-i",
        input_pattern,
        "-i",
        str(palette_path),
        "-lavfi",
        f"{scale_filter}[x];[x][1:v]paletteuse=dither=bayer:bayer_scale={bayer_scale}:diff_mode=rectangle",
        "-loop",
        "0",
        str(out_gif),
    ]
    subprocess.run(cmd_gif, check=True)
    return out_gif.stat().st_size


def encode_gif_under_limit(
    ffmpeg_exe: str,
    comp_frames_dir: Path,
    out_gif: Path,
    fps: int,
    base_size: int,
    max_kb: int,
    tmp_dir: Path,
) -> tuple[int, int, int]:
    """Encode GIF and automatically step down colors -> resolution until < max_kb."""
    max_bytes = max_kb * 1024
    ladder = [
        (base_size, 256, 3),
        (base_size, 160, 3),
        (base_size, 128, 2),
        (min(base_size, 448), 160, 3),
        (min(base_size, 448), 128, 2),
        (min(base_size, 400), 128, 2),
        (min(base_size, 400), 96, 1),
        (min(base_size, 360), 96, 1),
    ]
    last_size = base_size
    last_colors = 256
    last_bytes = 0

    for sz, colors, bayer in ladder:
        size_bytes = encode_gif_ffmpeg(ffmpeg_exe, comp_frames_dir, out_gif, fps, sz, colors, bayer, tmp_dir)
        last_size, last_colors, last_bytes = sz, colors, size_bytes
        print(f"  [GIF] {sz}x{sz} @ {colors} colors (bayer={bayer}) -> {size_bytes / 1024:.1f} KB")
        if size_bytes < max_bytes:
            return sz, colors, size_bytes

    return last_size, last_colors, last_bytes


def resolve_weapon_entry(entry: dict) -> dict:
    """Resolve a weapon's cast model & optional inspect animation from bundle JSON or explicit paths."""
    resolved = {"name": entry["name"]}
    if "cast" in entry:
        resolved["cast"] = entry["cast"]
        if "inspect_anim" in entry:
            resolved["inspect_anim"] = entry["inspect_anim"]
    elif "bundle" in entry:
        bundle_path = Path(entry["bundle"])
        if not bundle_path.is_file():
            raise FileNotFoundError(f"Weapon bundle not found: {bundle_path}")
        bundle = json.loads(bundle_path.read_text(encoding="utf-8"))
        resolved["cast"] = bundle["weapon_cast"]
        if "inspect_anim" in entry:
            resolved["inspect_anim"] = entry["inspect_anim"]
        else:
            anim_dir = Path(bundle.get("animations_dir", ""))
            if anim_dir.is_dir():
                # Prefer inspect -> reload_empty -> reload
                for pattern in ("*inspect*.cast", "*reload_empty.cast", "*reload.cast"):
                    matches = sorted(anim_dir.glob(pattern))
                    if matches:
                        resolved["inspect_anim"] = str(matches[0])
                        break
    else:
        raise ValueError(f"Weapon entry missing 'cast' or 'bundle': {entry}")

    if not Path(resolved["cast"]).is_file():
        raise FileNotFoundError(f"Weapon CAST not found: {resolved['cast']}")
    return resolved


def run_pack(
    pack_id: str,
    pack_cfg: dict,
    defaults: dict,
    args: argparse.Namespace,
    ffmpeg_exe: str,
) -> dict:
    mode = args.mode or defaults.get("mode", "showcase")
    resolution = args.size or int(defaults.get("resolution", 512))
    fps = args.fps or int(defaults.get("fps", 14))
    max_kb = args.max_kb or int(defaults.get("max_kb", 980))
    badge_text = defaults.get("badge_text", "")
    logo_path = pack_cfg.get("logo_path", defaults.get("logo_path"))
    backdrop_path = pack_cfg.get("backdrop_path", defaults.get("backdrop_path"))
    accent_color = pack_cfg.get("accent_color", defaults.get("accent_color", "#F2D400"))
    blender_exe = args.blender or defaults.get("blender_exe", "blender")
    output_dir = Path(args.output_dir or defaults.get("output_dir", REPO_ROOT / "output" / "workshop_covers"))
    output_dir.mkdir(parents=True, exist_ok=True)

    weapons = [resolve_weapon_entry(w) for w in pack_cfg["weapons"]]
    title = pack_cfg["title"]

    sec_per_weapon = float(pack_cfg.get("seconds_per_weapon", defaults.get("seconds_per_weapon", 0.72)))
    frames_per_weapon = max(6, int(round(sec_per_weapon * fps)))
    inspect_duration = float(pack_cfg.get("inspect_duration", defaults.get("inspect_duration", 2.0)))
    total_frames = frames_per_weapon * len(weapons) if mode == "showcase" else max(12, int(round(inspect_duration * fps)))

    print(f"\n=== Rendering pack: {pack_id} ({title}) | mode={mode} | {resolution}px @ {fps}fps | {total_frames} frames ===")

    with tempfile.TemporaryDirectory(prefix=f"cw25_cover_{pack_id}_") as tmp:
        tmp_dir = Path(tmp)
        raw_dir = tmp_dir / "raw_frames"
        comp_dir = tmp_dir / "comp_frames"
        job_path = tmp_dir / "job.json"

        job = {
            "repo_root": str(REPO_ROOT),
            "mode": mode,
            "resolution": resolution,
            "eevee_samples": int(defaults.get("eevee_samples", 32)),
            "frames_per_weapon": frames_per_weapon,
            "total_frames": total_frames,
            "turn_degrees": float(defaults.get("turn_degrees", 10.0)),
            "frames_dir": str(raw_dir),
            "weapons": weapons,
        }
        job_path.write_text(json.dumps(job, indent=2), encoding="utf-8")

        cmd_blender = [
            blender_exe,
            "--background",
            "--factory-startup",
            "--python-exit-code",
            "1",
            "--python",
            str(BLENDER_SCRIPT),
            "--",
            "--job",
            str(job_path),
        ]
        subprocess.run(cmd_blender, check=True)

        comp_files = composite_frames(
            raw_dir,
            comp_dir,
            resolution,
            badge_text,
            title,
            logo_path=logo_path,
            backdrop_path=backdrop_path,
            accent_color=accent_color,
        )

        # Save 512x512 static PNG first frame
        suffix = "" if mode == "showcase" else f"_{mode}"
        out_png = output_dir / f"cw25_iw7_{pack_id}{suffix}.png"
        out_gif = output_dir / f"cw25_iw7_{pack_id}{suffix}.gif"
        shutil.copy2(comp_files[0], out_png)

        final_res, final_colors, size_bytes = encode_gif_under_limit(
            ffmpeg_exe=ffmpeg_exe,
            comp_frames_dir=comp_dir,
            out_gif=out_gif,
            fps=fps,
            base_size=resolution,
            max_kb=max_kb,
            tmp_dir=tmp_dir,
        )

    return {
        "pack": pack_id,
        "title": title,
        "mode": mode,
        "resolution": f"{final_res}x{final_res}",
        "frames": len(comp_files),
        "fps": fps,
        "duration_s": round(len(comp_files) / fps, 2),
        "colors": final_colors,
        "size_kb": round(size_bytes / 1024.0, 1),
        "ok": size_bytes < max_kb * 1024,
        "gif": str(out_gif),
        "png": str(out_png),
    }


def print_summary(results: list[dict]) -> None:
    print("\n" + "=" * 96)
    print(f"{'PACK':<16} {'MODE':<10} {'RES':<9} {'FRAMES':<8} {'DUR':<6} {'COLORS':<7} {'SIZE(KB)':<10} {'STATUS'}")
    print("-" * 96)
    for r in results:
        status = "PASS (<980KB)" if r["ok"] else "OVER LIMIT"
        print(
            f"{r['pack']:<16} {r['mode']:<10} {r['resolution']:<9} "
            f"{r['frames']:<8} {r['duration_s']:<6.2f} {r['colors']:<7} {r['size_kb']:<10.1f} {status}"
        )
    print("=" * 96)
    for r in results:
        print(f"  GIF: {r['gif']}")
        print(f"  PNG: {r['png']}")


def main() -> None:
    parser = argparse.ArgumentParser(description="Generate Steam Workshop GIF covers for CW 2.5 IW7 weapon packs.")
    parser.add_argument("--config", type=Path, default=DEFAULT_CONFIG, help="Path to packs_config.json")
    parser.add_argument("--pack", action="append", help="Pack ID to render (repeatable, e.g. --pack assault_rifles)")
    parser.add_argument("--all", action="store_true", help="Render all packs in config")
    parser.add_argument("--mode", choices=["showcase", "inspect"], help="Override render mode")
    parser.add_argument("--size", type=int, help="Base square resolution (default 512)")
    parser.add_argument("--fps", type=int, help="Target FPS (default 14)")
    parser.add_argument("--max-kb", type=int, help="Hard GIF size limit in KB (default 980)")
    parser.add_argument("--blender", type=str, help="Override path to blender.exe")
    parser.add_argument("--output-dir", type=Path, help="Override output directory")
    args = parser.parse_args()

    cfg = json.loads(args.config.read_text(encoding="utf-8"))
    defaults = cfg.get("defaults", {})
    packs = cfg.get("packs", {})

    if args.all:
        target_packs = list(packs.keys())
    elif args.pack:
        target_packs = args.pack
    else:
        target_packs = ["assault_rifles"]

    for pid in target_packs:
        if pid not in packs:
            raise ValueError(f"Unknown pack '{pid}'. Available: {', '.join(packs.keys())}")

    ffmpeg_exe = find_ffmpeg()
    results = []
    for pid in target_packs:
        results.append(run_pack(pid, packs[pid], defaults, args, ffmpeg_exe))

    print_summary(results)


if __name__ == "__main__":
    main()
