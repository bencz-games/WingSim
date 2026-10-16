"""Builds the ground and pavement material textures from CC0 photoscans (ambientCG).

Reproducible: downloads the source archives with curl into assets/textures/work (git-ignored), then
writes the packed, calibrated maps used by Ground.fx (terrain) and Pavement.fx into
src/WingSim.Game/Content/Textures/Ground:

  <name>_albedo.jpg   2048², sRGB base colour; large-scale shading flattened and the mean linear
                      luminance calibrated to a measured albedo (so lighting stays physical)
  <name>_n.jpg        1024², tangent-space normal, OpenGL convention (ambientCG NormalGL)
  <name>_orh.jpg      1024², R = ambient occlusion, G = roughness, B = height (displacement, mean surface
                      at 0.5: parallax occlusion mapping and height-based blending). The `_orm` packing
                      with the metalness channel (always 0 on the ground) replaced by height: one
                      texture fewer per material in the pavement shader, whose 16 texture slots per
                      stage are shared with the lighting's.
JPEGs of data maps are written with 4:4:4 chroma (no subsampling), so the channels do not bleed.
  asphalt_n.jpg B     sealed-crack mask from the height map of a cracked asphalt scan (normal Z is rebuilt)

Usage:  python3 tools/textures/prepare_ground_textures.py   (needs curl, Pillow and NumPy)
Sources and licences are listed in src/WingSim.Game/Content/Textures/Ground/CREDITS.md.
"""
import os
import subprocess
import sys
import zipfile

import numpy as np
from PIL import Image

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
WORK = os.path.join(ROOT, "assets", "textures", "work")
OUT = os.path.join(ROOT, "src", "WingSim.Game", "Content", "Textures", "Ground")
RES = "2K-JPG"

# name: (ambientCG asset, target mean linear albedo (luminance), saturation scale, AO strength, flatten)
# Albedo targets: aged runway asphalt ~0.12 (fresh 0.05, very old 0.18), weathered concrete ~0.30,
# mown summer grass ~0.085 (strong green, low red), grass/soil mix ~0.11
# (Pinty & Verstraete; Taha 1997 urban surface albedos; ASTER spectral library broadband averages).
MATERIALS = {
    "asphalt": ("Asphalt015", 0.12, 0.6, 0.5, 0.85),
    "concrete": ("Concrete047A", 0.30, 0.35, 0.5, 0.85),
    "grass": ("Grass004", 0.085, 1.0, 0.6, 0.7),
    "grassdirt": ("Ground037", 0.11, 1.0, 0.5, 0.5),
}
CRACKS = "Asphalt026A"
# Maps the shaders do not read (kept out of the repository).
UNUSED = {"grassdirt_n.jpg", "asphalt_cracks.jpg"}


def fetch(asset):
    d = os.path.join(WORK, f"{asset}_{RES}")
    if os.path.isdir(d) and any(n.endswith("_Color.jpg") for n in os.listdir(d)):
        return d
    os.makedirs(d, exist_ok=True)
    z = os.path.join(d, "src.zip")
    url = f"https://ambientcg.com/get?file={asset}_{RES}.zip"
    subprocess.run(["curl", "-sSL", "--retry", "4", "--connect-timeout", "30", "-A", "Mozilla/5.0", "-o", z, url], check=True)
    with zipfile.ZipFile(z) as archive:
        for name in archive.namelist():
            if name.endswith(".jpg") and "/" not in name and ".." not in name:
                archive.extract(name, d)
    os.remove(z)
    return d


def find(d, suffix):
    for n in os.listdir(d):
        if n.endswith(suffix):
            return os.path.join(d, n)
    return None


def srgb_to_linear(c):
    return np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)


def linear_to_srgb(c):
    c = np.clip(c, 0.0, 1.0)
    return np.where(c <= 0.0031308, c * 12.92, 1.055 * np.power(c, 1 / 2.4) - 0.055)


def load(path, size, mode="RGB"):
    img = Image.open(path).convert(mode)
    if img.size != (size, size):
        img = img.resize((size, size), Image.LANCZOS)
    return np.asarray(img, dtype=np.float64) / 255.0


def blur_wrap(a, sigma):
    """Gaussian blur of a 2-D map with wrap-around (the maps tile), in the frequency domain."""
    h, w = a.shape
    fy = np.fft.fftfreq(h)[:, None]
    fx = np.fft.fftfreq(w)[None, :]
    kernel = np.exp(-2.0 * (np.pi * sigma) ** 2 * (fx * fx + fy * fy))
    return np.real(np.fft.ifft2(np.fft.fft2(a) * kernel))


def luminance(rgb):
    return rgb[..., 0] * 0.2126 + rgb[..., 1] * 0.7152 + rgb[..., 2] * 0.0722


def build_material(name, asset, target, saturation, ao_strength, flatten):
    d = fetch(asset)
    albedo = srgb_to_linear(load(find(d, "_Color.jpg"), 2048))

    # Flatten the low-frequency shading of the photoscan: that is what makes a tiled texture repeat
    # visibly. Macro variation is added back procedurally (world-space noise) in Ground.fx.
    lum = luminance(albedo)
    low = blur_wrap(lum, albedo.shape[0] / 10)
    albedo *= ((lum.mean() / np.maximum(low, 1e-4)) ** flatten)[..., None]

    lum = luminance(albedo)
    albedo = lum[..., None] + (albedo - lum[..., None]) * saturation
    albedo *= target / luminance(albedo).mean()
    Image.fromarray((linear_to_srgb(albedo) * 255 + 0.5).astype(np.uint8)).save(
        os.path.join(OUT, f"{name}_albedo.jpg"), quality=92, optimize=True)

    # Normal map, OpenGL convention (+Y = image up), unchanged apart from the resize.
    normal = load(find(d, "_NormalGL.jpg"), 1024)
    Image.fromarray((normal * 255 + 0.5).astype(np.uint8)).save(
        os.path.join(OUT, f"{name}_n.jpg"), quality=95, subsampling=0, optimize=True)

    # Height: full range, mean-centred at 0.5 so parallax and height blending see "0.5 = mean surface".
    height = load(find(d, "_Displacement.jpg"), 1024, "L")
    height = np.clip((height - height.mean()) / max(4.0 * height.std(), 1e-3) + 0.5, 0.0, 1.0)

    # ORH: occlusion, roughness, height. Scans without an AO map get a cavity term from the height map
    # (local depth below the blurred surface).
    ao_path = find(d, "_AmbientOcclusion.jpg")
    if ao_path:
        ao = load(ao_path, 1024, "L")
    else:
        ao = np.clip(1.0 - 2.5 * np.maximum(blur_wrap(height, 6.0) - height, 0.0), 0.0, 1.0)
    ao = 1.0 - ao_strength + ao_strength * ao
    rough = load(find(d, "_Roughness.jpg"), 1024, "L")
    orh = np.stack([ao, rough, height], axis=-1)
    Image.fromarray((orh * 255 + 0.5).astype(np.uint8)).save(
        os.path.join(OUT, f"{name}_orh.jpg"), quality=95, subsampling=0, optimize=True)

    srgb_mean = linear_to_srgb(albedo.reshape(-1, 3).mean(axis=0))
    print(f"{name:10s} {asset:12s} mean linear {albedo.reshape(-1, 3).mean(axis=0).round(4)} sRGB {srgb_mean.round(3)}"
          f" rough {rough.mean():.2f} ao {ao.mean():.2f}")


def build_cracks():
    """Sealed-crack mask, stored in the blue channel of asphalt_n.jpg (the shader rebuilds the normal's Z
    from X and Y, so B is free; it saves a sampler register in Pavement.fx)."""
    d = fetch(CRACKS)
    height = load(find(d, "_Displacement.jpg"), 1024, "L")
    # Cracks are the narrow valleys of the height map: band-pass it (drop the aggregate grain and the
    # large-scale undulation), normalise and keep the deep side with a soft threshold.
    band = blur_wrap(height, 16) - blur_wrap(height, 1.5)
    crack = np.clip((band / band.std() - 1.5) / 1.5, 0.0, 1.0)
    path = os.path.join(OUT, "asphalt_n.jpg")
    normal = np.asarray(Image.open(path).convert("RGB"), dtype=np.float64) / 255.0
    normal[..., 2] = crack
    Image.fromarray((normal * 255 + 0.5).astype(np.uint8)).save(path, quality=95, subsampling=0, optimize=True)
    print(f"cracks     {CRACKS:12s} coverage {(crack > 0.5).mean():.3f} (asphalt_n.jpg blue)")


def main():
    os.makedirs(WORK, exist_ok=True)
    os.makedirs(OUT, exist_ok=True)
    for name, spec in MATERIALS.items():
        build_material(name, *spec)
    build_cracks()
    for name in UNUSED:
        path = os.path.join(OUT, name)
        if os.path.exists(path):
            os.remove(path)
    return 0


if __name__ == "__main__":
    sys.exit(main())
