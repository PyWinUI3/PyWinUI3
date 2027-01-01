"""从 i18n/strings.json 生成 Python 与 C# 双语词条表。

用法：python tools/gen_l10n.py
"""
from __future__ import annotations

import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "i18n" / "strings.json"
PY_OUT = ROOT / "python" / "uniiewinui3" / "l10n_catalog.py"
CS_OUT = ROOT / "host" / "UniieWinUI3.Host" / "L10n.Catalog.cs"


def main() -> None:
    entries = json.loads(SOURCE.read_text(encoding="utf-8"))
    py_lines = [
        '"""自动生成的五语言词条表，由 tools/gen_l10n.py 从 i18n/strings.json 生成。"""',
        "",
        "CATALOG: dict[str, dict[str, str]] = {",
    ]
    for e in entries:
        py_lines.append("    " + json.dumps(e["key"], ensure_ascii=False) + ": {")
        for lang in ("zh-CN", "zh-HK", "zh-TW", "en-US", "en-GB"):
            py_lines.append("        " + json.dumps(lang) + ": "
                            + json.dumps(e[lang], ensure_ascii=False) + ",")
        py_lines.append("    },")
    py_lines.append("}")
    PY_OUT.write_text("\n".join(py_lines) + "\n", encoding="utf-8", newline="")

    cs_lines = [
        "namespace UniieWinUI3.Host;",
        "",
        "internal static partial class L10n",
        "{",
        "    private static readonly Dictionary<string, Dictionary<string, string>> Catalog = BuildCatalog();",
        "",
        "    private static Dictionary<string, Dictionary<string, string>> BuildCatalog()",
        "    {",
        "        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);",
    ]
    for e in entries:
        vals = ", ".join(json.dumps(e[lang], ensure_ascii=False) for lang in
                         ("zh-CN", "zh-HK", "zh-TW", "en-US", "en-GB"))
        pairs = ", ".join(
            "[" + json.dumps(lang) + "] = " + json.dumps(e[lang], ensure_ascii=False)
            for lang in ("zh-CN", "zh-HK", "zh-TW", "en-US", "en-GB")
        )
        cs_lines.append("        result[" + json.dumps(e["key"], ensure_ascii=False)
                        + "] = new Dictionary<string, string>(StringComparer.Ordinal) { "
                        + pairs + " };")
    cs_lines += [
        "        return result;",
        "    }",
        "}",
    ]
    CS_OUT.write_text("\n".join(cs_lines) + "\n", encoding="utf-8", newline="")
    print("generated", len(entries), "entries")


if __name__ == "__main__":
    main()
