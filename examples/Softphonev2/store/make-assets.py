"""Makes the MSIX package's tile and icon images (store/Assets) from the app's icon, desktop/softphone.svg,
and the two logos Partner Center's Store listing asks for (store/listing-images).

The SVG is drawn once at 2160 px by headless Edge (it's on every Windows machine with the WebView2
Runtime's sibling, and draws the SVG exactly as the app's page does), then each image is cut from
that with Pillow. Run it again whenever softphone.svg changes:

    python make-assets.py

The sizes are the ones Windows asks for: each logo at scales 100 to 400, and the app-list icon at
the target sizes the taskbar, Start and Explorer use, plated and unplated. The icon is its own
dark rounded square, so it fills the small images; on the tiles it sits in the middle at 60% of
the height, on a transparent background. The listing's 1:1 app tile icon (300 px) and 1:1 box art
(2160 px) are the icon alone.
"""

import os
import subprocess
import sys
import tempfile
import time
from pathlib import Path

from PIL import Image

HERE = Path(__file__).resolve().parent
SVG = HERE.parent / "desktop" / "softphone.svg"
ASSETS = HERE / "Assets"
LISTING = HERE / "listing-images"
MASTER = 2160

EDGE_PATHS = [
    Path(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")) / "Microsoft/Edge/Application/msedge.exe",
    Path(os.environ.get("ProgramFiles", r"C:\Program Files")) / "Microsoft/Edge/Application/msedge.exe",
]

SCALES = [100, 125, 150, 200, 400]
TARGET_SIZES = [16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256]

# name: (width, height at scale 100, how much of the height the icon takes)
LOGOS = {
    "Square44x44Logo": (44, 44, 1.0),
    "StoreLogo": (50, 50, 1.0),
    "SmallTile": (71, 71, 0.6),
    "Square150x150Logo": (150, 150, 0.6),
    "Wide310x150Logo": (310, 150, 0.6),
    "LargeTile": (310, 310, 0.6),
}


def render_master(out: Path) -> Image.Image:
    edge = next((p for p in EDGE_PATHS if p.exists()), None)
    if edge is None:
        sys.exit("Microsoft Edge wasn't found; it draws the SVG.")
    # Edge's own processes may still hold files in the profile when it returns, hence ignore_cleanup_errors.
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
        page = Path(tmp) / "icon.html"
        page.write_text(
            "<!DOCTYPE html><html><body style='margin:0;background:transparent'>"
            f"<img src='{SVG.as_uri()}' width='{MASTER}' height='{MASTER}' style='display:block'>"
            "</body></html>",
            encoding="utf-8",
        )
        subprocess.run(
            [str(edge), "--headless=new", "--disable-gpu", "--hide-scrollbars",
             "--default-background-color=00000000", f"--window-size={MASTER},{MASTER}",
             f"--user-data-dir={Path(tmp) / 'profile'}", f"--screenshot={out}", page.as_uri()],
            check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=60,
        )
        # msedge.exe hands over to a browser process and returns before the screenshot is written.
        deadline, last = time.monotonic() + 60, -1
        while time.monotonic() < deadline:
            size = out.stat().st_size if out.exists() else -1
            if size > 0 and size == last:
                break
            last = size
            time.sleep(0.5)
        else:
            sys.exit("Edge didn't write the screenshot.")
    img = Image.open(out).convert("RGBA")
    if img.size != (MASTER, MASTER):
        sys.exit(f"Edge drew {img.size}, not {MASTER}x{MASTER}.")
    return img


def place(master: Image.Image, width: int, height: int, fraction: float) -> Image.Image:
    side = max(1, round(height * fraction))
    icon = master.resize((side, side), Image.LANCZOS, reducing_gap=3.0)
    canvas = Image.new("RGBA", (width, height), (0, 0, 0, 0))
    canvas.alpha_composite(icon, ((width - side) // 2, (height - side) // 2))
    return canvas


def main() -> None:
    ASSETS.mkdir(exist_ok=True)
    for old in ASSETS.glob("*.png"):
        old.unlink()
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
        master = render_master(Path(tmp) / "master.png")

    count = 0
    for name, (w, h, fraction) in LOGOS.items():
        for scale in SCALES:
            img = place(master, round(w * scale / 100), round(h * scale / 100), fraction)
            img.save(ASSETS / f"{name}.scale-{scale}.png", optimize=True)
            count += 1
    for size in TARGET_SIZES:
        img = place(master, size, size, 1.0)
        img.save(ASSETS / f"Square44x44Logo.targetsize-{size}.png", optimize=True)
        img.save(ASSETS / f"Square44x44Logo.targetsize-{size}_altform-unplated.png", optimize=True)
        img.save(ASSETS / f"Square44x44Logo.targetsize-{size}_altform-lightunplated.png", optimize=True)
        count += 3
    print(f"{count} images in {ASSETS}")

    LISTING.mkdir(exist_ok=True)
    place(master, 300, 300, 1.0).save(LISTING / "AppTileIcon-300.png", optimize=True)
    master.save(LISTING / "BoxArt-2160.png", optimize=True)
    print(f"2 images in {LISTING}")


if __name__ == "__main__":
    main()
