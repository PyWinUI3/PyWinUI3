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

# 表键 = 简体中文原文；每个值按语言代码给出对应译文。
CATALOG: dict[str, dict[str, str]] = {
    "正在加载环境...": {
        "zh-CN": "正在加载环境...",
        "zh-HK": "正在載入環境...",
        "zh-TW": "正在載入環境...",
        "en-US": "Loading environment...",
        "en-GB": "Loading environment...",
    },
    "正在加载": {
        "zh-CN": "正在加载",
        "zh-HK": "正在載入",
        "zh-TW": "正在載入",
        "en-US": "Loading",
        "en-GB": "Loading",
    },
    "加载失败": {
        "zh-CN": "加载失败",
        "zh-HK": "載入失敗",
        "zh-TW": "載入失敗",
        "en-US": "Failed to load",
        "en-GB": "Failed to load",
    },
    "启动失败": {
        "zh-CN": "启动失败",
        "zh-HK": "啟動失敗",
        "zh-TW": "啟動失敗",
        "en-US": "Startup failed",
        "en-GB": "Startup failed",
    },
    "应用": {
        "zh-CN": "应用",
        "zh-HK": "應用程式",
        "zh-TW": "應用程式",
        "en-US": "Application",
        "en-GB": "Application",
    },
    "确定": {
        "zh-CN": "确定",
        "zh-HK": "確定",
        "zh-TW": "確定",
        "en-US": "OK",
        "en-GB": "OK",
    },
    "取消": {
        "zh-CN": "取消",
        "zh-HK": "取消",
        "zh-TW": "取消",
        "en-US": "Cancel",
        "en-GB": "Cancel",
    },
    "确认": {
        "zh-CN": "确认",
        "zh-HK": "確認",
        "zh-TW": "確認",
        "en-US": "Confirm",
        "en-GB": "Confirm",
    },
    "提示": {
        "zh-CN": "提示",
        "zh-HK": "提示",
        "zh-TW": "提示",
        "en-US": "Notice",
        "en-GB": "Notice",
    },
    "输入": {
        "zh-CN": "输入",
        "zh-HK": "輸入",
        "zh-TW": "輸入",
        "en-US": "Input",
        "en-GB": "Input",
    },
    "用户取消": {
        "zh-CN": "用户取消",
        "zh-HK": "使用者取消",
        "zh-TW": "使用者取消",
        "en-US": "Cancelled by user",
        "en-GB": "Cancelled by user",
    },
    "未知原因": {
        "zh-CN": "未知原因",
        "zh-HK": "未知原因",
        "zh-TW": "未知原因",
        "en-US": "Unknown reason",
        "en-GB": "Unknown reason",
    },
    "未知错误": {
        "zh-CN": "未知错误",
        "zh-HK": "未知錯誤",
        "zh-TW": "未知錯誤",
        "en-US": "Unknown error",
        "en-GB": "Unknown error",
    },
    "[uniiewinui3] 尚未安装宿主（UniieWinUI3.Host.exe）。\n  请运行以下命令从 GitHub Release 下载并安装宿主：\n  {cmd}": {
        "zh-CN": "[uniiewinui3] 尚未安装宿主（UniieWinUI3.Host.exe）。\n  请运行以下命令从 GitHub Release 下载并安装宿主：\n  {cmd}",
        "zh-HK": "[uniiewinui3] 尚未安裝宿主（UniieWinUI3.Host.exe）。\n  請執行以下命令從 GitHub Release 下載並安裝宿主：\n  {cmd}",
        "zh-TW": "[uniiewinui3] 尚未安裝宿主（UniieWinUI3.Host.exe）。\n  請執行以下命令從 GitHub Release 下載並安裝宿主：\n  {cmd}",
        "en-US": "[uniiewinui3] The host (UniieWinUI3.Host.exe) is not installed.\n  Run the following command to download and install it from GitHub Release:\n  {cmd}",
        "en-GB": "[uniiewinui3] The host (UniieWinUI3.Host.exe) is not installed.\n  Run the following command to download and install it from GitHub Release:\n  {cmd}",
    },
}

_current = "zh-CN"

def normalize_lang(raw: str | None) -> str:
    """把区域设置字符串归一到 LOCALES 之一。"""
    if not raw:
        return "zh-CN"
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
        # 同语系回退：繁体中文回退 zh-CN，英文各变体互备
        if entry:
            if _current.startswith("zh"):
                result = entry.get("zh-CN")
            elif _current.startswith("en"):
                result = entry.get("en-US") or entry.get("en-GB")
        if not result:
            result = text
    if kwargs:
        try:
            return result.format(**kwargs)
        except (KeyError, IndexError, ValueError):
            return result
    return result
