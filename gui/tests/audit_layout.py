"""Programmatic layout audit: find clipped widgets and zero-size frames."""
import os, sys, tkinter as tk
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import kw1281_gui as G

root = tk.Tk()
app = G.App(root)
root.update_idletasks(); root.update()

def walk(w, depth=0):
    for child in w.winfo_children():
        yield child, depth
        yield from walk(child, depth + 1)

problems = []
for w, d in walk(root):
    cls = w.winfo_class()
    if cls in ("Frame", "Toplevel") and not w.winfo_ismapped():
        continue
    width, height = w.winfo_width(), w.winfo_height()
    rw, rh = w.winfo_reqwidth(), w.winfo_reqheight()
    txt = ""
    try:
        txt = str(w.cget("text"))[:40]
    except Exception:
        pass
    if width < rw - 2 and cls in ("Label", "Button"):
        problems.append(f"CLIPPED-WIDTH {cls:<10} {width}<{rw} {txt!r}")
    if height < rh - 2 and cls in ("Label", "Entry"):
        problems.append(f"CLIPPED-HEIGHT {cls:<10} {height}<{rh} {txt!r}")
    if width <= 1 or height <= 1:
        problems.append(f"ZERO-SIZE {cls:<10} {txt!r}")

print(f"{len(problems)} layout problems")
for p in problems[:40]:
    print("  " + p)

# geometry of the main panels
for name in ("stack", "param_card", "param_wrap", "preview", "log"):
    w = getattr(app, name, None)
    if w is not None:
        print(f"{name:<12} x={w.winfo_x():<5} y={w.winfo_y():<5} {w.winfo_width()}x{w.winfo_height()}")
print("root", root.winfo_width(), "x", root.winfo_height())
root.destroy()
