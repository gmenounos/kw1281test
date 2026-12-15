"""Headless functional test: drive the app's Run path and print what the log got."""
import os, sys, time, tkinter as tk
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import kw1281_gui as G

root = tk.Tk()
import traceback
def report(exc, val, tb):
    print('TK-EXC:', ''.join(traceback.format_exception(exc, val, tb))[-900:])
root.report_callback_exception = report
app = G.App(root)
app.port_var.set("COM99")
app.select_command("readident")
app.tree.selection_set("readident")
root.update()

# suppress modal dialogs so the test can't hang
G.messagebox.showerror = lambda *a, **k: print("DIALOG-ERROR:", a[1][:200] if len(a) > 1 else a)
G.messagebox.askyesno = lambda *a, **k: True

app.run()
deadline = time.time() + 240
while time.time() < deadline and app.running:
    root.update()
    time.sleep(0.1)

text = app.log.get("1.0", "end-1c")
print("= running:", app.running, "| status:", app.status.cget("text"))
print("= log lines:", len(text.splitlines()))
print("= log tail:")
for line in text.splitlines()[-6:]:
    print("   ", line)
print("= autosave dir:", os.listdir(os.path.join(app.outdir, "logs")) if os.path.isdir(os.path.join(app.outdir, "logs")) else "none")
root.destroy()
