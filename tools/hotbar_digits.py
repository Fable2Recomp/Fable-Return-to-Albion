#!/usr/bin/env python3
"""Redraws the Hotbar mod's key numbers from the launcher's font.

    tools/hotbar_digits.py [font]   (default: Godot/assets/launcher/EBGaramond-Medium.ttf)

Run it after the launcher's font changes. The drawing is the mod's own (source/make_art.py), which
also writes the bar's other pictures and ui/hud.json; this touches only art/gui/hud/hotbar_digit*.png.
"""
import importlib.util
import os
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MOD = os.path.join(ROOT, "Fable2", "mods-src", "hotbar")
FONT = os.path.join(ROOT, "Godot", "assets", "launcher", "EBGaramond-Medium.ttf")


def main(face):
    sys.dont_write_bytecode = True
    spec = importlib.util.spec_from_file_location("make_art", os.path.join(MOD, "source", "make_art.py"))
    make_art = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(make_art)
    for number in "1234567890":
        path = os.path.join(MOD, "art", "gui", "hud", f"hotbar_digit{number}.png")
        make_art.digit(number, face).save(path, optimize=True)
        print(os.path.relpath(path, ROOT))


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else FONT)
