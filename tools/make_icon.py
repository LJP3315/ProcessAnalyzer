"""生成 ProcessAnalyzer 的应用图标（多尺寸 .ico）。

设计：蓝紫渐变的圆角方块 + 白色"进程树"图形（1 个父节点 + 2 个子节点），
与界面主色（#2563EB → #7C3AED）一致，且在 16px 下仍可辨认。
"""
from PIL import Image, ImageDraw

S = 1024          # 绘制分辨率（4 倍超采样）
BASE = 256        # 图标基准尺寸
FACTOR = S // BASE


def lerp(a, b, t):
    return tuple(round(a[i] + (b[i] - a[i]) * t) for i in range(3))


def build_gradient(size):
    """左上 → 右下的线性渐变。"""
    top = (37, 99, 235)      # #2563EB
    bottom = (124, 58, 237)  # #7C3AED
    img = Image.new("RGB", (size, size))
    px = img.load()
    for y in range(size):
        for x in range(size):
            # 对角线投影
            t = (x / (size - 1) * 0.45 + y / (size - 1) * 0.55)
            px[x, y] = lerp(top, bottom, t)
    return img


def rounded_mask(size, radius):
    mask = Image.new("L", (size, size), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, size - 1, size - 1], radius=radius, fill=255)
    return mask


def draw_tree(draw, scale, color=(255, 255, 255, 255)):
    """在 256 坐标系下绘制进程树图形（按 scale 放大）。"""
    def s(v):
        return int(round(v * scale))

    stroke = s(12)

    # 父节点
    draw.ellipse([s(128 - 21), s(72 - 21), s(128 + 21), s(72 + 21)], fill=color)
    # 主干 + 横梁
    draw.rectangle([s(128) - stroke // 2, s(72), s(128) + stroke // 2, s(122)], fill=color)
    draw.rectangle([s(66), s(122) - stroke // 2, s(190), s(122) + stroke // 2], fill=color)
    # 两条支干
    draw.rectangle([s(66) - stroke // 2, s(122), s(66) + stroke // 2, s(168)], fill=color)
    draw.rectangle([s(190) - stroke // 2, s(122), s(190) + stroke // 2, s(168)], fill=color)
    # 子节点
    draw.ellipse([s(66 - 20), s(172 - 20), s(66 + 20), s(172 + 20)], fill=color)
    draw.ellipse([s(190 - 20), s(172 - 20), s(190 + 20), s(172 + 20)], fill=color)


def build_icon(size):
    body = build_gradient(size)
    icon = Image.new("RGBA", (size, size), (0, 0, 0, 0))

    # 透明圆角遮罩
    mask = rounded_mask(size, radius=int(size * 0.22))
    icon.paste(body, (0, 0), mask)

    # 顶部高光（轻微，提升质感）
    gloss = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    ImageDraw.Draw(gloss).rounded_rectangle(
        [0, 0, size - 1, int(size * 0.55)], radius=int(size * 0.22), fill=(255, 255, 255, 20))
    gloss.putalpha(Image.composite(gloss.getchannel("A"), Image.new("L", (size, size), 0), mask))
    icon = Image.alpha_composite(icon, gloss)

    overlay = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    draw_tree(ImageDraw.Draw(overlay), scale=size / 256.0)
    return Image.alpha_composite(icon, overlay)


if __name__ == "__main__":
    import os

    out_dir = os.path.join("ProcessAnalyzer", "Assets")
    os.makedirs(out_dir, exist_ok=True)

    master = build_icon(S).resize((BASE, BASE), Image.LANCZOS)
    master.save(os.path.join(out_dir, "app.png"))

    sizes = [16, 24, 32, 48, 64, 128, 256]
    master.save(
        os.path.join(out_dir, "app.ico"),
        format="ICO",
        sizes=[(s, s) for s in sizes],
    )
    print("saved:", os.path.join(out_dir, "app.ico"))
    for s in (256, 48, 32, 16):
        preview = master.resize((s, s), Image.LANCZOS)
        preview.save(os.path.join(out_dir, f"_preview-{s}.png"))
    print("done")
