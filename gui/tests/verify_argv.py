"""Verify every generated argv against the real kw1281test.exe (v1.0.12).

The tool validates arguments *before* it opens the serial port, so running each
command against the non-existent port COM99 tells us whether our argument
string parsed:
  - accepted -> "Opening ... port COM99" / "Unable to open port ..."
  - rejected -> the tool dumps "Usage: KW1281Test PORT BAUD ADDRESS COMMAND"

Each run gets its own working directory because the tool appends to
KW1281Test.log in cwd (a shared file makes concurrent runs fail).

Launching this exe costs 20-40 s here (Defender scans the 13.7 MB single-file
bundle), so runs are done in parallel.
"""
import concurrent.futures as cf
import os
import subprocess
import sys
import tempfile
import time

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import kw1281_gui as G

EXE = os.path.join(G.APP_DIR, "bin", "kw1281test.exe")
USAGE = "Usage: KW1281Test PORT BAUD ADDRESS COMMAND"


def sample_values(spec):
    vals = {}
    for f in spec["fields"]:
        if f["kind"] == "check":
            vals[f["key"]] = False
        elif f["kind"] == "choice":
            vals[f["key"]] = f.get("default") or f["choices"][0]
        elif f["kind"] == "pairs":
            vals[f["key"]] = "0x10 0x8A"
        elif f["kind"] == "file_in":
            vals[f["key"]] = EXE
        elif f["kind"] == "file_out":
            vals[f["key"]] = os.path.join(tempfile.gettempdir(), f"t_{spec['id']}.bin")
        else:
            vals[f["key"]] = f.get("default") or "1"
    return vals


def one(spec):
    argv, err = G.build_argv(spec, sample_values(spec), "COM99", "10400", "17")
    if err:
        return spec["id"], "BUILD-FAIL", err, ""
    workdir = tempfile.mkdtemp(prefix="kw1281_" + spec["id"] + "_")
    started = time.time()
    try:
        p = subprocess.run([EXE] + argv, capture_output=True, timeout=180, cwd=workdir,
                           stdin=subprocess.DEVNULL,
                           creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        out = (p.stdout + p.stderr).decode("utf-8", "replace")
        rc = p.returncode
    except subprocess.TimeoutExpired as exc:
        out = (exc.stdout or b"").decode("utf-8", "replace")
        rc = "timeout"
    except Exception as exc:
        return spec["id"], "ERROR", str(exc), ""

    secs = time.time() - started
    if USAGE in out:
        status = "REJECTED"
    elif "Unable to open port" in out or "Opening" in out:
        status = "accepted"
    elif out.strip():
        status = "accepted?"
    else:
        status = "NO-OUTPUT"
    tail = [l for l in out.strip().splitlines() if l.strip()][-2:]
    return spec["id"], status, "rc=%s %.0fs" % (rc, secs), " | ".join(tail)


def main():
    started = time.time()
    results = []
    with cf.ThreadPoolExecutor(max_workers=4) as pool:
        for res in pool.map(one, G.CMDS):
            results.append(res)
            cid, status, meta, tail = res
            print("%-10s %-24s %s" % (status, cid, meta), flush=True)
            if status not in ("accepted", "accepted?"):
                print("           " + tail, flush=True)

    bad = [r for r in results if r[1] not in ("accepted", "accepted?")]
    print("\n%d/%d accepted in %.0fs" % (len(results) - len(bad), len(results),
                                         time.time() - started))
    if bad:
        print("Needs attention:")
        for cid, status, meta, tail in bad:
            print("  %-24s %s %s\n    %s" % (cid, status, meta, tail))
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
