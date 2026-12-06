"""fix-save-load-freeze 对照实验：启动游戏并判定是否到达主菜单。

用法：python live_freeze_test.py --launches 5 --label baseline [--timeout 200]
判定：主菜单 = 紫色占比 > 30%；加载界面 = 暗色占比 > 80%。
"""
from __future__ import annotations

import argparse
import json
import os
import subprocess
import sys
import time

from PIL import Image, ImageGrab

GAME_DIR = r"C:\SteamLibrary\steamapps\common\Melvor Idle 2"
OUT_DIR = os.path.join(GAME_DIR, "freeze-test")
os.makedirs(OUT_DIR, exist_ok=True)


def classify(im: Image.Image) -> str:
    px = list(im.convert("RGB").resize((160, 90)).getdata())
    n = len(px)
    purple = sum(1 for r, g, b in px if b > r + 20 and b > 60)
    dark = sum(1 for r, g, b in px if r + g + b < 120)
    if purple * 100 // n > 30:
        return "MAIN_MENU"
    if dark * 100 // n > 80:
        return "LOADING"
    return "OTHER"


def game_running() -> bool:
    out = subprocess.run(["tasklist", "/FI", "IMAGENAME eq Melvor2.exe"],
                         capture_output=True, text=True).stdout
    return "Melvor2.exe" in out


def launch():
    subprocess.run(["cmd", "/c", "start", "", "steam://rungameid/3218350"],
                   capture_output=True)


def kill():
    subprocess.run(["taskkill", "/IM", "Melvor2.exe", "/F"],
                   capture_output=True)


def run_once(label: str, index: int, timeout: int) -> dict:
    result = {"label": label, "index": index, "states": [], "final": None}
    launch()
    deadline = time.time() + timeout
    last_state = None
    while time.time() < deadline:
        if not game_running():
            time.sleep(5)
            continue
        try:
            im = ImageGrab.grab()
        except Exception:
            time.sleep(5)
            continue
        state = classify(im)
        result["states"].append(state)
        if state != last_state:
            print(f"  [{index}] t={int(time.time() - start_time)}s {state}")
            last_state = state
        if state == "MAIN_MENU":
            im.save(os.path.join(OUT_DIR, f"{label}_{index}_menu.png"))
            result["final"] = "MAIN_MENU"
            return result
        time.sleep(10)
    im = ImageGrab.grab()
    im.save(os.path.join(OUT_DIR, f"{label}_{index}_final.png"))
    result["final"] = last_state or "NO_PROCESS"
    return result


start_time = time.time()

if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--launches", type=int, default=5)
    ap.add_argument("--label", required=True)
    ap.add_argument("--timeout", type=int, default=200)
    args = ap.parse_args()

    results = []
    for i in range(1, args.launches + 1):
        print(f"启动 {i}/{args.launches} ({args.label})")
        kill()
        time.sleep(3)
        r = run_once(args.label, i, args.timeout)
        results.append(r)
        kill()
        time.sleep(3)

    path = os.path.join(OUT_DIR, f"{args.label}.json")
    with open(path, "w", encoding="utf-8") as f:
        json.dump(results, f, ensure_ascii=False, indent=2)
    ok = sum(1 for r in results if r["final"] == "MAIN_MENU")
    print(f"\n{args.label}: {ok}/{len(results)} 到达主菜单")
