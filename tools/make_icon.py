"""アプリのアイコン(app.ico)を生成する。マイコン(足のある四角)の中にタスクの帯(タイムライン)を描くだけの軽量なもの。"""
import os
from PIL import Image, ImageDraw

S = 256
img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
d = ImageDraw.Draw(img)
# 足
for i in range(5):
    p = 56 + i * 36
    for (x0, y0, x1, y1) in [(p - 7, 14, p + 7, 44), (p - 7, 212, p + 7, 242), (14, p - 7, 44, p + 7), (212, p - 7, 242, p + 7)]:
        d.rounded_rectangle([x0, y0, x1, y1], radius=4, fill=(176, 186, 200, 255))
# 本体
d.rounded_rectangle([36, 36, 220, 220], radius=26, fill=(24, 40, 72, 255))
# タスクの帯
rows = [((90, 200, 255), [(58, 92), (120, 140), (170, 196)]),
        ((70, 210, 140), [(92, 120), (140, 170)]),
        ((255, 175, 60), [(196, 200), (58, 58)]),
        ((239, 68, 68), [(84, 92), (162, 170)])]
y = 66
for col, spans in rows:
    for a, b in spans:
        if b > a:
            d.rectangle([a, y, b, y + 22], fill=col + (255,))
    y += 34
d.ellipse([186, 186, 204, 204], fill=(255, 255, 255, 255))
img.save("src/RtosSim.App/app.ico", sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
img.save("docs/icon.png")
print("ok")
