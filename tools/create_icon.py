"""Generate the lightweight KFKScope application icon (Pillow, development only)."""
from pathlib import Path
from PIL import Image, ImageDraw

image = Image.new("RGBA", (256, 256), (0, 0, 0, 0))
draw = ImageDraw.Draw(image)
draw.rounded_rectangle((8, 8, 248, 248), radius=52, fill="#03110D", outline="#214237", width=5)
draw.line([(40, 140), (79, 140), (102, 65), (142, 197), (174, 107), (216, 107)],
          fill="#00E27B", width=14, joint="curve")
image.save(Path(__file__).resolve().parent.parent / "src/ScopeDesk/scope.ico",
           sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
