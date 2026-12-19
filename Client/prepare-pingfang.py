"""为本机 iLink 准备简体苹方 UI。来源和说明见 SOURCE，限学习研究使用。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import tempfile
import urllib.request

from fontTools.feaLib.builder import addOpenTypeFeaturesFromString
from fontTools.ttLib import TTFont
from font_pages import install

SOURCE = "https://github.com/ACT-02/PingFangUI-VF"
VERSION = "21.4d1e1"
FILE = "PingFangUI.tahoe.26.4.1.wght.wdth.ttc"
SOURCE_HASH = "d1705d6a5e8e4c5981ec39ffd12effb7854c8bd4c20b5dba7e2db922f558e7c7"
OUTPUT = f"PingFangUI-SC-{VERSION}-Desk1.ttf"
OUTPUT_HASH = "4b690f576d931b57df2261c9652a040610831c062ac10bdacc2bd1e4d75f3ced"

# 本机 SF Pro Text / Display 的正常 trak，单位为 1/2048 em。20 起换用 Display。
# 原文件没有苹方的 trak。按参考图测得的字面和字步之比，保持中文在 1 em 格内居中。
# GPOS 只对整字宽的字形生效，不改变字形轮廓、字重、可变轴或未启用功能的应用。
METRICS = json.loads((Path(__file__).parent / "src" / "font-metrics.json").read_text(encoding="utf-8"))
SCALE = METRICS["hanScale"]


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def prepare(source, dest):
    if digest(source) != SOURCE_HASH:
        raise SystemExit("TTC 的 SHA-256 不符，请检查版本和下载是否完整。")
    with TTFont(source, fontNumber=0, lazy=True, recalcTimestamp=False) as font:
        if font["name"].getDebugName(1) != "PingFang UI SC" or "GPOS" in font or font["head"].unitsPerEm != 1000:
            raise SystemExit("不支持的苹方字体版本。")
        metrics = font["hmtx"].metrics
        # 只覆盖可直接取字的全角字符。计入无编码的连续字形范围会使部分
        # HarfBuzz 版本跳过整张 GPOS 表，且会误调 .notdef 等保留字形。
        mapped = set(font.getBestCmap().values())
        full = " ".join(g for g in font.getGlyphOrder() if g in mapped and metrics[g][0] == 1000)
        rules = ["languagesystem DFLT dflt;", "languagesystem hani dflt;", f"@full = [{full}];"]
        center = round(500 * (1 / SCALE - 1))
        for size, value in enumerate(METRICS["track2048"], METRICS["firstSize"]):
            extra = round(1000 * ((1 - value / 2048) / SCALE - 1))
            tag = f"pd{size}"
            rules.append(f"feature {tag} {{ pos @full <{center} 0 {extra} 0>; }} {tag};")
        addOpenTypeFeaturesFromString(font, "\n".join(rules), tables=["GPOS"])
        font.save(dest)
    actual = digest(dest)
    if actual != OUTPUT_HASH:
        raise SystemExit(f"结果与内置版本不符，请使用 fonttools==4.69.1。SHA-256 {actual}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("collection", nargs="?", type=Path, help="已下载的 21.4d1e1 TTC，省略时从原项目下载")
    args = parser.parse_args()
    target = Path(os.environ["LOCALAPPDATA"]) / "iLink" / "Fonts"
    target.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=target) as work:
        source = args.collection
        if source is None:
            source = Path(work) / FILE
            url = f"{SOURCE}/releases/download/{VERSION}/{FILE}"
            with urllib.request.urlopen(url, timeout=90) as response, source.open("wb") as output:
                shutil.copyfileobj(response, output)
        staged = Path(work) / OUTPUT
        prepare(source, staged)
        final = target / OUTPUT
        if not final.exists() or digest(final) != OUTPUT_HASH:
            staged.replace(final)
        install(final)
        notice = target / f"PingFangUI-{VERSION}-SOURCE.txt"
        notice.write_text(f"{SOURCE}/releases/tag/{VERSION}\n{SOURCE}#使用许可\n"
                          "仅供学习和研究使用，不得商用。简体字面由原 TTC 提取，另加本应用专用的字距调整功能。\n",
                          encoding="utf-8")
        print(final, OUTPUT_HASH)


if __name__ == "__main__":
    main()
