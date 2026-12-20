# -*- coding: utf-8 -*-
"""PicNote 记事本主题应用图标：青绿圆角底 + 纸张 + 文字线 + 橙粉笔。
配色取自截图 Logo：#4A9D9E / #2E7D7E / #FFB4A2 / #1E1E1E。
4x 超采样后 LANCZOS 缩小，生成多尺寸 ICO。"""
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent
RESOURCES = ROOT / "src" / "Resources"

S = 1024  # 4x supersample of 256
def sc(v):
    return int(round(v * S / 256.0))

TEAL      = (74, 157, 158, 255)   # #4A9D9E
TEAL_DK   = (46, 125, 126, 255)   # #2E7D7E
TEAL_LT   = (150, 205, 205, 255)
SALMON    = (255, 180, 162, 255)  # #FFB4A2
INK       = (30, 30, 30, 255)     # #1E1E1E
PAPER     = (248, 250, 249, 255)
SHADOW    = (20, 40, 40, 70)
LINE      = (163, 196, 195, 255)

img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
d = ImageDraw.Draw(img)

# 1) 青绿圆角方形底
d.rounded_rectangle([sc(8), sc(8), sc(248), sc(248)], radius=sc(58), fill=TEAL)
# 顶部柔和高光（扁平中带轻微层次）
d.rounded_rectangle([sc(18), sc(16), sc(238), sc(96)], radius=sc(48), fill=(120, 190, 190, 40))

# 2) 纸张阴影
d.rounded_rectangle([sc(66), sc(50), sc(212), sc(224)], radius=sc(14), fill=SHADOW)
# 3) 纸张主体
d.rounded_rectangle([sc(58), sc(42), sc(204), sc(216)], radius=sc(14), fill=PAPER)

# 4) 左侧装订孔（记事本特征）
for cy in (82, 129, 176):
    d.ellipse([sc(70), sc(cy-5), sc(80), sc(cy+5)], fill=TEAL_LT)

# 5) 文字线：标题（粗）+ 正文（细）
d.rounded_rectangle([sc(92), sc(70), sc(176), sc(80)], radius=sc(5), fill=TEAL_DK)
for y, x2 in ((100, 186), (120, 170), (140, 186), (160, 148)):
    d.rounded_rectangle([sc(92), sc(y), sc(x2), sc(y+6)], radius=sc(3), fill=LINE)

# 6) 橙粉笔：斜放在右下角，压住纸张边
# 笔身（旋转矩形用多边形近似）
d.polygon([
    (sc(150), sc(214)), (sc(164), sc(222)),
    (sc(232), sc(154)), (sc(218), sc(140)),
], fill=SALMON)
# 笔尖
d.polygon([
    (sc(218), sc(140)), (sc(232), sc(154)), (sc(240), sc(130)),
], fill=INK)
# 笔身高光
d.line([(sc(160), sc(212)), (sc(224), sc(148))], fill=(255, 220, 210, 180), width=sc(4))

# 生成多尺寸 ICO
base = img.resize((256, 256), Image.LANCZOS)
RESOURCES.mkdir(parents=True, exist_ok=True)
ico_path = RESOURCES / "app.ico"
base.save(ico_path, format="ICO", sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
base.save(ROOT / "icon_preview.png")
# 首页大图标专用高分辨率 PNG：从 1024 超采样直接缩到 512，避免 WPF 解码多帧 ICO 时选中小尺寸帧放大导致模糊。
hero = img.resize((512, 512), Image.LANCZOS)
hero_path = RESOURCES / "app-hero.png"
hero.save(hero_path, format="PNG", optimize=True)
print("ICO_OK", ico_path, ico_path.stat().st_size)
print("HERO_OK", hero_path, hero_path.stat().st_size)
