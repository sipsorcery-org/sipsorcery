"""Makes the iOS app icon, Assets.xcassets/AppIcon.appiconset/AppIcon-1024.png, from the app's icon,
../desktop/softphone.svg. Run it again whenever softphone.svg changes:

    python make-icon.py

The SVG is drawn by headless Edge, as ../store/make-assets.py does for the Windows images (it borrows
that script's renderer). iOS wants a single 1024 px square, opaque, with no rounded corners of its
own: it rounds them itself. So the icon's dark rounded square is cut out edge to edge, and its
corners filled with the same dark gradient, before it's scaled down.

It also makes CallKitIcon.png, the icon CallKit shows on its call screen's button back to the app
(CXProviderConfiguration.iconTemplateImageData): the lime glyph alone, white with its shape in the
alpha channel, 40 points square at 3x. CallKit uses only the alpha.
"""

import importlib.util
import tempfile
from pathlib import Path

from PIL import Image

HERE = Path(__file__).resolve().parent
OUT = HERE / "Assets.xcassets" / "AppIcon.appiconset" / "AppIcon-1024.png"
SIZE = 1024
TEMPLATE = HERE / "CallKitIcon.png"
TEMPLATE_SIZE = 120

# softphone.svg's viewBox is 48 units; its rounded square runs from 2 to 46, filled with a gradient
# from #171d15 at the top to #060805 at the bottom.
VIEWBOX, INSET = 48, 2
TOP, BOTTOM = (0x17, 0x1D, 0x15), (0x06, 0x08, 0x05)


def load_store_script():
    spec = importlib.util.spec_from_file_location("make_assets", HERE.parent / "store" / "make-assets.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def gradient(side: int) -> Image.Image:
    column = Image.new("RGBA", (1, side))
    for y in range(side):
        t = y / (side - 1)
        column.putpixel((0, y), tuple(round(a + (b - a) * t) for a, b in zip(TOP, BOTTOM)) + (255,))
    return column.resize((side, side), Image.NEAREST)


def main() -> None:
    store = load_store_script()
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
        master = store.render_master(Path(tmp) / "master.png")

    edge = round(store.MASTER * INSET / VIEWBOX)
    square = master.crop((edge, edge, store.MASTER - edge, store.MASTER - edge))
    filled = gradient(square.width)
    filled.alpha_composite(square)
    icon = filled.convert("RGB").resize((SIZE, SIZE), Image.LANCZOS, reducing_gap=3.0)

    OUT.parent.mkdir(parents=True, exist_ok=True)
    icon.save(OUT, optimize=True)
    print(f"{OUT} ({icon.width}x{icon.height}, {icon.mode})")

    # The glyph is the lime on the dark square: its green channel, from dark (0) to lime (255).
    green = square.convert("RGB").getchannel("G")
    alpha = green.point(lambda g: max(0, min(255, round((g - 40) * 255 / (190 - 40)))))
    template = Image.new("RGBA", square.size, (255, 255, 255, 0))
    template.putalpha(alpha)
    template = template.resize((TEMPLATE_SIZE, TEMPLATE_SIZE), Image.LANCZOS, reducing_gap=3.0)
    template.save(TEMPLATE, optimize=True)
    print(f"{TEMPLATE} ({template.width}x{template.height}, {template.mode})")


if __name__ == "__main__":
    main()
