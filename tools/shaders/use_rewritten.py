"""Switch effects of the Vulkan content project from their placeholder to the rewritten SM 6.0 effect.

    python3 -I tools/shaders/use_rewritten.py NAME...

For each NAME: Content.mgcb of src/WingSim.Game.Vulkan builds src/WingSim.Shaders/Passes/NAME.fx, and the placeholder
src/WingSim.Shaders/Placeholders/NAME.fx is deleted. Temporary, like the placeholders.
"""
import os
import sys

root = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "src")
mgcb = os.path.join(root, "WingSim.Game.Vulkan", "Content", "Content.mgcb")
text = open(mgcb).read()
for name in sys.argv[1:]:
    if not os.path.exists(os.path.join(root, "WingSim.Shaders", "Passes", name + ".fx")):
        raise SystemExit(f"{name}: no Passes/{name}.fx")
    old = f"/build:../../WingSim.Shaders/Placeholders/{name}.fx;Shaders/{name}.fx"
    new = f"/build:../../WingSim.Shaders/Passes/{name}.fx;Shaders/{name}.fx"
    if old in text:
        text = text.replace(old, new)
    elif new not in text:
        raise SystemExit(f"{name}: not in Content.mgcb")
    placeholder = os.path.join(root, "WingSim.Shaders", "Placeholders", name + ".fx")
    if os.path.exists(placeholder):
        os.remove(placeholder)
    print("rewritten:", name)
open(mgcb, "w").write(text)
