"""Launch the GUI offscreen-ish, pick a command, and save a PNG of the window."""
import ctypes
import ctypes.wintypes as wt
import os
import sys
import time
import tkinter as tk

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from PIL import ImageGrab
import kw1281_gui as G

USER32 = ctypes.windll.user32


def grab(root, path):
    for _ in range(30):
        root.update()
        time.sleep(0.03)
    hwnd = USER32.GetParent(root.winfo_id()) or root.winfo_id()
    rect = wt.RECT()
    USER32.GetWindowRect(hwnd, ctypes.byref(rect))
    box = (rect.left, rect.top, rect.right, rect.bottom)
    ImageGrab.grab(bbox=box, all_screens=True).save(path)
    print("saved", path, box)


def main():
    out = os.path.join(G.APP_DIR, "tests")
    root = tk.Tk()
    app = G.App(root)
    app.port_var.set("COM3")
    root.attributes("-topmost", True)
    root.update()

    which = sys.argv[1] if len(sys.argv) > 1 else "default"
    if which == "params":
        app.select_command("loadedc15flash")
        app.tree.selection_set("loadedc15flash")
    elif which == "dump":
        app.select_command("dumpvdobank")
        app.tree.selection_set("dumpvdobank")
    elif which == "run":
        app.select_command("readident")
        app.tree.selection_set("readident")
        root.update()
        app.run()
        deadline = time.time() + 200
        while time.time() < deadline and (app.running or not app.log.get("1.0", "end").strip()):
            root.update()
            time.sleep(0.1)
        time.sleep(1)
    elif which == "actuator":
        app.select_command("actuatortest")
        app.awaiting_input = True
        app.input_bar.grid()
        app.set_status("Waiting for your choice", G.T["warn"])
    grab(root, os.path.join(out, f"shot_{which}.png"))
    root.destroy()


if __name__ == "__main__":
    main()
