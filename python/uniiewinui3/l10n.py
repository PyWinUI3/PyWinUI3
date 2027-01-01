"""UniieWinUI3 本地化（L10n）。

支持 5 种语言：简体中文（zh-CN）、繁体中文-中国香港（zh-HK）、
繁体中文-中国台湾（zh-TW）、美式英语（en-US）、英式英语（en-GB）。

用法：``tr("正在加载环境...")`` 或 ``tr("节点 {node}: 未知事件", node=node_id)``。
表键即简体中文原文；查不到时回退到简体中文原文，保证不会因缺词条崩溃。

语言来源优先级：环境变量 ``UNIIEWINUI3_LANG`` → 系统区域设置 → ``zh-CN``。
"""

from __future__ import annotations

import locale
import os
from typing import Any

LOCALES = ("zh-CN", "zh-HK", "zh-TW", "en-US", "en-GB")
LANG_ENV = "UNIIEWINUI3_LANG"

from .l10n_catalog import CATALOG

_current = "en-US"

def normalize_lang(raw: str | None) -> str:
    """把区域设置字符串归一到 LOCALES 之一。"""
    if not raw:
        return "en-US"
    tag = str(raw).strip().replace("_", "-")
    low = tag.lower()
    if low in ("zh-hk", "zh-mo", "zh-hant-hk"):
        return "zh-HK"
    if low in ("zh-tw", "zh-hant-tw"):
        return "zh-TW"
    if low.startswith("zh"):
        return "zh-CN"
    if low in ("en-gb", "en-uk"):
        return "en-GB"
    if low.startswith("en"):
        return "en-US"
    return "zh-CN"

def detect_lang() -> str:
    env = os.environ.get(LANG_ENV)
    if env:
        return normalize_lang(env)
    try:
        sys_lang, _ = locale.getlocale()
    except Exception: # noqa: BLE001
        sys_lang = None
    return normalize_lang(sys_lang)

_current = detect_lang()

def get_lang() -> str:
    return _current

def set_lang(lang: str | None) -> None:
    """切换当前语言（传 None 恢复自动检测）。"""
    global _current
    _current = detect_lang() if lang is None else normalize_lang(lang)

def tr(text: str, **kwargs: Any) -> str:
    """按当前语言翻译；缺词条时回退原文。kwargs 用于 format 占位符。"""
    entry = CATALOG.get(text)
    result = entry.get(_current) if entry else None
    if not result:
        if entry:
            result = entry.get("en-US") or entry.get("en-GB") or entry.get("zh-CN")
        if not result:
            result = text
    if kwargs:
        try:
            return result.format(**kwargs)
        except (KeyError, IndexError, ValueError):
            return result
    return result
