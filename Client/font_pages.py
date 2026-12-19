"""按固定字符范围切分苹方 UI。所有账户使用同一套分片，不读取聊天数据。"""
import hashlib
import json
from pathlib import Path
import tempfile

import uharfbuzz as hb


def subsets(path):
    # 应用仅以默认字宽使用苹方。保留字重轴与实际启用的排印功能。
    face = hb.Face(path.read_bytes())
    codes = set(face.unicodes)
    common = {ord(bytes([a, b]).decode("gb2312", errors="ignore") or "\0")
              for a in range(0xb0, 0xd8) for b in range(0xa1, 0xff)}
    common.update({ord("浏")})
    common.update(c for c in codes if c < 0x3400 or 0xfe10 <= c <= 0xffef)
    common.intersection_update(codes)
    pages = [("core", common)]
    other = codes - common
    for i in range(6, 20):
        pages.append((f"{i:02x}", {c for c in other if c >> 11 == i}))
    pages += [("compat", {c for c in other if 0xa000 <= c < 0x20000}),
              ("ext1", {c for c in other if 0x20000 <= c < 0x24000}),
              ("ext2", {c for c in other if 0x24000 <= c < 0x28000}),
              ("ext3", {c for c in other if c >= 0x28000})]
    if set.union(*(chars for _, chars in pages)) != codes:
        raise ValueError("分片未覆盖完整字符集")
    for name, chars in pages:
        cfg = hb.SubsetInput()
        cfg.unicode_set.update(chars)
        cfg.name_id_set.clear()
        cfg.name_id_set.invert()
        cfg.name_lang_id_set.clear()
        cfg.name_lang_id_set.invert()
        cfg.layout_feature_tag_set.clear()
        for feature in ["locl", "ccmp", "kern", "halt", "chws", "palt", "liga"] + [f"pd{n}" for n in range(11, 29)]:
            cfg.layout_feature_tag_set.add(int.from_bytes(feature.encode("ascii"), "big"))
        if not cfg.pin_axis_to_default(face, "wdth"):
            raise ValueError("无法固定默认字宽")
        result = hb.subset(face, cfg)
        if not chars.issubset(result.unicodes) or "hani" not in result.get_table_script_tags("GPOS"):
            raise ValueError("字体子集缺字或字距数据无效")
        yield name, result.blob.data


def install(path):
    folder = path.parent
    manifest = json.loads(Path(__file__).with_name("font-pages.json").read_text(encoding="utf-8"))
    with tempfile.TemporaryDirectory(dir=folder) as work:
        for ident, data in subsets(path):
            name = f"Han1-{ident}.ttf"
            digest = hashlib.sha256(data).hexdigest()
            if manifest.pop(name, None) != digest:
                raise ValueError("字体分片校验失败，请使用 uharfbuzz==0.57.0")
            (Path(work) / name).write_bytes(data)
        if manifest:
            raise ValueError("缺少预期的字体分片")
        for page in Path(work).glob("*.ttf"):
            target = folder / page.name
            if not target.is_file() or target.read_bytes() != page.read_bytes():
                page.replace(target)
