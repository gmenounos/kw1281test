#!/usr/bin/env python3
"""
KW1281 GUI -- a desktop front-end for kw1281test (gmenounos/kw1281test).

Wraps the command-line tool: pick a port, baud and controller address, choose a
command, fill in its parameters, and run it with live output streaming.

No third-party dependencies -- standard library tkinter only.
"""

import json
import os
import queue
import re
import shutil
import subprocess
import sys
import threading
import time
import tkinter as tk
import urllib.request
import zipfile
from tkinter import filedialog, messagebox, ttk

APP_NAME = "KW1281 GUI"
APP_DIR = os.path.dirname(os.path.abspath(__file__))
SETTINGS_PATH = os.path.join(APP_DIR, "settings.json")
DEFAULT_EXE = os.path.join(APP_DIR, "bin", "kw1281test.exe")

T = {
    "bg": "#0e1116",
    "panel": "#151b23",
    "panel2": "#1b232d",
    "field": "#0b0f14",
    "border": "#28323e",
    "text": "#e6edf5",
    "dim": "#8b9aad",
    "accent": "#4ea3ff",
    "accent_dark": "#2f6ea8",
    "ok": "#43d17f",
    "warn": "#f2b544",
    "err": "#ff6b6b",
    "sel": "#1f3550",
}

FONT = ("Segoe UI", 9)
FONT_B = ("Segoe UI Semibold", 9)
FONT_H = ("Segoe UI Semibold", 11)
FONT_TITLE = ("Segoe UI Semibold", 13)
MONO = ("Consolas", 9)

# Controller addresses are parsed as HEX by the tool (Program.cs: int.Parse(args[2], HexNumber)).
ADDRESSES = [
    "01", "09", "15", "17", "19", "25", "35", "37", "46", "56", "7C",
]
ADDRESS_NAMES = {
    "01": "Engine (ECU)",
    "09": "Central electrics",
    "15": "Airbag",
    "17": "Instrument cluster",
    "19": "CAN gateway",
    "25": "Immobiliser",
    "35": "Central locking",
    "37": "Navigation",
    "46": "Comfort control module",
    "56": "Radio",
    "7C": "Radio (manufacturing)",
}

BAUDS = ["10400", "9600", "4800", "19200", "38400", "115200"]
SPEEDS = ["low", "medium", "high"]


# --------------------------------------------------------------------------
# Command specification
# --------------------------------------------------------------------------
# kind:      int | choice | file_in | file_out | check | pairs
# emit:      pos (default) | flag | flagval
# required:  must be filled
# auto:      file_out fields get an automatic name when left blank
# hint:      small helper line under the control


def I(key, label, **kw):
    d = dict(key=key, label=label, kind="int")
    d.update(kw)
    return d


def C(key, label, choices, default=None, **kw):
    d = dict(key=key, label=label, kind="choice", choices=choices,
             default=default if default is not None else choices[0])
    d.update(kw)
    return d


def FIN(label="Image file", **kw):
    d = dict(key="file", label=label, kind="file_in", required=True)
    d.update(kw)
    return d


def FOUT(label="Output file", **kw):
    d = dict(key="file", label=label, kind="file_out", auto=True)
    d.update(kw)
    return d


def K(key, label, flag, **kw):
    d = dict(key=key, label=label, kind="check", flag=flag, default=False)
    d.update(kw)
    return d


def SPEED_FIELD(token="speed"):
    return C(token, "Link speed", SPEEDS, "medium",
             hint="Flash loader link speed. Drop to 'low' if writes fail.")


CMDS = [
    # ---------------- Diagnostics ----------------
    dict(id="readident", token="ReadIdent", title="Read identification",
         group="Diagnostics",
         note="Controller part number, software version, coding and workshop code.",
         fields=[]),

    dict(id="readfaultcodes", token="ReadFaultCodes", title="Read fault codes",
         group="Diagnostics", fields=[]),

    dict(id="clearfaultcodes", token="ClearFaultCodes", title="Clear fault codes",
         group="Diagnostics", risk="warn",
         note="Erases stored DTCs. Read them first if you need a record.",
         fields=[]),

    dict(id="autoscan", token="AutoScan", title="AutoScan all addresses",
         group="Diagnostics", long_run=True,
         note="Scans controller addresses 00-7F in both parities. Expect several minutes.",
         fields=[]),

    dict(id="readsoftwareversion", token="ReadSoftwareVersion",
         title="Read software version", group="Diagnostics", fields=[]),

    dict(id="reset", token="Reset", title="Reset controller",
         group="Diagnostics", risk="warn",
         note="Ends the diagnostic session and restarts the controller.",
         fields=[]),

    dict(id="actuatortest", token="ActuatorTest", title="Actuator test",
         group="Diagnostics", interactive=True,
         note="Stepped output test. The tool pauses between actuators; use Next / Quit (or N / Q).",
         fields=[]),

    dict(id="basicsetting", token="BasicSetting", title="Basic setting",
         group="Diagnostics",
         fields=[I("group", "Group", required=True, min=0, max=255,
                   hint="Group 0 = raw controller data.")]),

    dict(id="groupread", token="GroupRead", title="Measuring blocks",
         group="Diagnostics",
         fields=[I("group", "Group", required=True, min=0, max=255,
                   hint="Group 0 = raw controller data."),
                 K("fastinit", "Fast init (ISO 14230)", "fastinit",
                   hint="Only a late CAN-init EDC16 that ignores a cold slow init needs this.")]),

    dict(id="mapeeprom", token="MapEeprom", title="Map EEPROM layout",
         group="Diagnostics", fields=[]),

    dict(id="getclusterid", token="GetClusterId", title="Get cluster ID",
         group="Diagnostics", fields=[]),

    # ---------------- Adaptation & coding ----------------
    dict(id="adaptationread", token="AdaptationRead", title="Adaptation - read channel",
         group="Adaptation & coding",
         fields=[I("channel", "Channel", required=True, min=0, max=99),
                 I("login", "Login (optional)", min=0, max=65535)]),

    dict(id="adaptationtest", token="AdaptationTest", title="Adaptation - test value",
         group="Adaptation & coding",
         fields=[I("channel", "Channel", required=True, min=0, max=99),
                 I("value", "Value", required=True, min=0, max=65535),
                 I("login", "Login (optional)", min=0, max=65535)]),

    dict(id="adaptationsave", token="AdaptationSave", title="Adaptation - save value",
         group="Adaptation & coding", risk="warn",
         fields=[I("channel", "Channel", required=True, min=0, max=99),
                 I("value", "Value", required=True, min=0, max=65535),
                 I("login", "Login (optional)", min=0, max=65535)]),

    dict(id="setsoftwarecoding", token="SetSoftwareCoding", title="Set software coding",
         group="Adaptation & coding", risk="warn",
         fields=[I("coding", "Coding", required=True,
                   hint="Decimal (4361) or hex (0x1109)."),
                 I("workshop", "Workshop code", required=True,
                   hint="Decimal (4361) or hex (0x1109).")]),

    dict(id="findlogins", token="FindLogins", title="Find login code",
         group="Adaptation & coding", long_run=True,
         fields=[I("login", "Known good login", required=True, min=0, max=65535,
                   hint="Brute-forces the login around a value you know works.")]),

    dict(id="getskc", token="GetSKC", title="Get SKC (immobiliser code)",
         group="Adaptation & coding", fields=[]),

    dict(id="togglerb4mode", token="ToggleRB4Mode", title="Toggle RB4 mode",
         group="Adaptation & coding", fields=[]),

    # ---------------- Memory reads ----------------
    dict(id="dumpeeprom_range", token="DumpEeprom", title="Dump EEPROM (range)",
         group="Memory reads",
         fields=[I("start", "Start", required=True,
                   hint="Decimal (0) or hex (0x0)."),
                 I("length", "Length", required=True,
                   hint="Bytes: decimal (2048) or hex (0x800)."),
                 FOUT()]),

    dict(id="dumpeeprom_whole", token="DumpEeprom", title="Dump EEPROM (whole chip)",
         group="Memory reads",
         note="Short form DumpEeprom FILENAME - only valid for airbag (15) or cluster (17) addresses.",
         fields=[FOUT(label="Output file (optional)")]),

    dict(id="dumpmem", token="DumpMem", title="Dump memory",
         group="Memory reads",
         fields=[I("start", "Start", required=True, hint="e.g. 0x2000"),
                 I("length", "Length", required=True, hint="e.g. 0x10000"),
                 FOUT()]),

    dict(id="dumpram", token="DumpRam", title="Dump RAM",
         group="Memory reads",
         fields=[I("start", "Start", required=True, hint="e.g. 0x2000"),
                 I("length", "Length", required=True, hint="e.g. 0x10000"),
                 FOUT()]),

    dict(id="dumprom", token="DumpRom", title="Dump ROM",
         group="Memory reads",
         fields=[I("start", "Start", required=True, hint="e.g. 0x2000"),
                 I("length", "Length", required=True, hint="e.g. 0x10000"),
                 FOUT()]),

    dict(id="dumprbxmem", token="DumpRBxMem", title="Dump RBx memory (range)",
         group="Memory reads",
         fields=[I("start", "Start", required=True, default="0x10400"),
                 I("length", "Length", required=True, default="0x400"),
                 FOUT()]),

    dict(id="dumprbxmem_whole", token="DumpRBxMem", title="Dump RBx memory (whole, cluster)",
         group="Memory reads",
         note="Short form DumpRBxMem FILENAME - controller address must be 17 (cluster).",
         fields=[FOUT(label="Output file (optional)")]),

    dict(id="dumprbxmemodd", token="DumpRBxMemOdd", title="Dump RBx memory (odd-parity wakeup)",
         group="Memory reads",
         note="Same as DumpRBxMem but wakes the cluster with an odd-parity sync.",
         fields=[I("start", "Start", required=True, default="0x10400"),
                 I("length", "Length", required=True, default="0x400"),
                 FOUT()]),

    dict(id="dumpmarellimem", token="DumpMarelliMem", title="Dump Marelli memory",
         group="Memory reads",
         fields=[I("start", "Start", required=True, default="0xC00"),
                 I("length", "Length", required=True, default="0x400"),
                 FOUT()]),

    dict(id="dumpccmrom", token="DumpCcmRom", title="Dump CCM ROM",
         group="Memory reads", note="Undocumented in the tool's usage text.",
         fields=[FOUT(label="Output file (optional)")]),

    dict(id="readeeprom", token="ReadEeprom", title="Read one EEPROM byte",
         group="Memory reads",
         fields=[I("address", "Address", required=True, hint="Decimal (4361) or hex (0x1109).")]),

    dict(id="readram", token="ReadRAM", title="Read one RAM byte",
         group="Memory reads",
         fields=[I("address", "Address", required=True, hint="Decimal (4361) or hex (0x1109).")]),

    dict(id="readrom", token="ReadROM", title="Read one ROM byte",
         group="Memory reads",
         fields=[I("address", "Address", required=True, hint="Decimal (4361) or hex (0x1109).")]),

    # ---------------- Platform dumps ----------------
    dict(id="dumpedc15eeprom", token="DumpEdc15Eeprom", title="EDC15 - dump EEPROM",
         group="Platform dumps",
         fields=[FOUT()]),

    dict(id="dumps12h256", token="DumpS12H256", title="MC9S12H256 - flash + EEPROM",
         group="Platform dumps", risk="bench",
         note="Uploads a RAM service and triggers it from the CAN0 TX interrupt. Bench use only.",
         fields=[FOUT(label="Output file (optional)"),
                 K("flash", "Flash only (--flash)", "--flash"),
                 K("eeprom", "EEPROM only (--eeprom)", "--eeprom")]),

    dict(id="dumps12h256eeprom", token="DumpS12H256Eeprom",
         title="MC9S12H256 - EEPROM (safe)",
         group="Platform dumps", risk="bench",
         note="0x03-only read; protected ranges come back as 0xFF.",
         fields=[FOUT(label="Output file (optional)")]),

    dict(id="dumps12h256ram", token="DumpS12H256Ram", title="MC9S12H256 - RAM",
         group="Platform dumps", risk="bench",
         fields=[I("start", "Start", required=True, default="0x0"),
                 I("length", "Length", required=True, default="0x1000"),
                 FOUT()]),

    dict(id="dumpvdobank", token="DumpVdoBank", title="VDO cluster - bank dump",
         group="Platform dumps", risk="bench",
         note="Writes a RAM stub and hijacks the dispatcher. Bench use only; power-cycle recovers a wedged cluster.",
         fields=[I("bank", "Bank (1-7)", required=True, min=1, max=7, default="1"),
                 FOUT(),
                 I("start", "Resume offset (optional)", min=0, max=0x7FFF,
                   hint="0x0000-0x7FFF. Non-zero resumes an interrupted dump.")]),

    dict(id="dumpvdonecrom", token="DumpVdoNecRom", title="VDO FIS - NEC ROM",
         group="Platform dumps", risk="bench",
         fields=[FOUT(label="Output file (optional)")]),

    dict(id="dumpvdonecromhigh", token="DumpVdoNecRomHigh", title="VDO FIS - NEC ROM (upper bank)",
         group="Platform dumps", risk="bench",
         note="Reads 0x10000-0x1FFFF through a PRAM stub via the display task's return address.",
         fields=[FOUT(label="Output file (optional)"),
                 I("start", "Resume offset (optional)", min=0)]),

    dict(id="dumpmarelliflash", token="DumpMarelliFlash", title="Marelli cluster - flash",
         group="Platform dumps",
         note="Eight 16 KB pages through the PPAGE window (128 KB clusters).",
         fields=[FOUT(label="Output file (optional)"),
                 C("baud", "Dump baud", ["9600", "19200", "38400"], "9600",
                   emit="flagval", flag="--baud",
                   hint="Argument is --baud N.")]),

    dict(id="dumpmarelliagdeeprom", token="DumpMarelliAgdEeprom",
         title="Marelli AGD - EEPROM (SLCAN)",
         group="Platform dumps",
         note="Requires an SLCAN device (e.g. CANable) on the port; baud and address are ignored.",
         fields=[FOUT(label="Image file"),
                 K("verbose", "Verbose (--verbose)", "--verbose")]),

    # ---------------- Flash reads ----------------
    dict(id="dumpedc15flash", token="DumpEdc15Flash", title="EDC15 - dump flash",
         group="Flash (ECU)", long_run=True,
         fields=[SPEED_FIELD(), FOUT(label="Output file (optional)")]),

    dict(id="dumpedc15flashboot", token="DumpEdc15FlashBoot", title="EDC15 - dump flash (boot mode)",
         group="Flash (ECU)", risk="bench",
         note="ECU must be physically in C167 boot mode before power-up. Fixed 28800 baud.",
         fields=[FOUT(label="Output file (optional)")]),

    dict(id="dumpedc16flash", token="DumpEdc16Flash", title="EDC16 - dump flash (2 MB)",
         group="Flash (ECU)", long_run=True,
         fields=[FOUT(label="Output file (optional)"), SPEED_FIELD()]),

    # ---------------- Writes ----------------
    dict(id="loadeeprom", token="LoadEeprom", title="Write EEPROM from file",
         group="Writes (careful)", risk="danger",
         fields=[I("start", "Start", required=True, hint="Decimal or hex."),
                 FIN()]),

    dict(id="loadedc15eeprom", token="LoadEdc15Eeprom", title="EDC15 - write EEPROM",
         group="Writes (careful)", risk="danger",
         fields=[I("start", "Start (optional)", min=0, max=511,
                   hint="0-511 decimal or 0x00-0x1FF. Default 0."),
                 FIN()]),

    dict(id="loadedc15flash", token="LoadEdc15Flash", title="EDC15 - write flash",
         group="Writes (careful)", risk="danger",
         fields=[FIN(), SPEED_FIELD(),
                 K("full", "Write every sector (full)", "full",
                   hint="Default: skip sectors whose checksum already matches."),
                 K("noverify", "Skip checksum verify (noverify)", "noverify")]),

    dict(id="loadedc15flashboot", token="LoadEdc15FlashBoot",
         title="EDC15 - write flash (boot mode)",
         group="Writes (careful)", risk="danger",
         note="ECU must be physically in C167 boot mode before power-up.",
         fields=[FIN()]),

    dict(id="loadedc16flash", token="LoadEdc16Flash", title="EDC16 - write flash (2 MB)",
         group="Writes (careful)", risk="danger", needs_console=True,
         note="If checksums mismatch, this build asks [y/N] on the keyboard - that needs a real "
              "console, so this command runs in its own console window.",
         fields=[FIN(), SPEED_FIELD(),
                 K("full", "Write every block (full)", "full"),
                 K("unverified", "Skip checksum verify (unverified)", "unverified"),
                 K("fastinit", "Fast init prime (fastinit)", "fastinit")]),

    dict(id="writeeeprom", token="WriteEeprom", title="Write one EEPROM byte",
         group="Writes (careful)", risk="danger",
         fields=[I("address", "Address", required=True, hint="Decimal or hex."),
                 I("value", "Value", required=True, min=0, max=255,
                   hint="0-255 decimal or 0x00-0xFF.")]),

    dict(id="writeedc15eeprom", token="WriteEdc15Eeprom",
         title="EDC15 - write EEPROM bytes",
         group="Writes (careful)", risk="danger",
         fields=[dict(key="pairs", label="Address / value pairs", kind="pairs",
                      required=True,
                      hint="One pair per line: address value  (0x10 0x8A). Address 0-0x1FF, value 0-0xFF.")]),

    dict(id="writeram", token="WriteRAM", title="Write one RAM byte",
         group="Writes (careful)", risk="danger",
         fields=[I("address", "Address", required=True, hint="Decimal or hex."),
                 I("value", "Value", required=True, min=0, max=255)]),

    dict(id="writeepromaudic5", token="WriteEepromAudiC5",
         title="Audi C5 - write EEPROM image",
         group="Writes (careful)", risk="danger",
         note="Undocumented in the tool's usage text.",
         fields=[I("address", "Address", required=True, hint="Decimal or hex."),
                 FIN()]),

    # ---------------- Radio ----------------
    dict(id="clarionvwpremium4safecode", token="ClarionVWPremium4SafeCode",
         title="Clarion Premium 4 - safe code", group="Radio", fields=[]),

    dict(id="delcovwpremium5safecode", token="DelcoVWPremium5SafeCode",
         title="Delco Premium 5 - safe code", group="Radio", fields=[]),
]

CMD_BY_ID = {c["id"]: c for c in CMDS}

GROUP_ORDER = [
    "Diagnostics",
    "Adaptation & coding",
    "Memory reads",
    "Platform dumps",
    "Flash (ECU)",
    "Writes (careful)",
    "Radio",
]


# --------------------------------------------------------------------------
# Argument building (pure functions -- testable without a GUI)
# --------------------------------------------------------------------------

def parse_num(text):
    """Accept 123 or 0x7B. Returns int or None."""
    text = str(text).strip().replace("_", "")
    if not text:
        return None
    try:
        if text.lower().startswith(("0x", "-0x")):
            return int(text, 16)
        return int(text, 10)
    except ValueError:
        return None


def build_argv(spec, values, port, baud, addr):
    """Return (argv_list, error). argv excludes the exe path."""
    if not port or not str(port).strip():
        return None, "Pick a serial port first."
    if not str(baud).strip() or parse_num(baud) is None:
        return None, "Baud rate must be a number (10400 for KW1281)."
    if not str(addr).strip():
        return None, "Pick a controller address (e.g. 17 for the cluster)."
    if addr_int(addr) is None:
        return None, f"Address '{addr}' must be hex (e.g. 01, 17, 46, 56)."

    argv = [str(port).strip(), str(baud).strip(), addr_arg(addr), spec["token"]]

    for f in spec["fields"]:
        kind = f["kind"]
        key = f["key"]
        raw = values.get(key, "")
        raw = "" if raw is None else str(raw).strip()

        if kind == "check":
            if values.get(key):
                argv.append(f["flag"])
            continue

        if not raw:
            if f.get("required"):
                return None, f"{f['label']} is required."
            continue

        if kind == "int":
            num = parse_num(raw)
            if num is None:
                return None, f"{f['label']}: '{raw}' is not a number (use 123 or 0x7B)."
            lo, hi = f.get("min"), f.get("max")
            if lo is not None and num < lo:
                return None, f"{f['label']}: {num} is below the minimum of {lo}."
            if hi is not None and num > hi:
                return None, f"{f['label']}: {num} is above the maximum of {hi}."
            tokens = [raw]
        elif kind == "choice":
            tokens = [raw]
        elif kind == "file_in":
            path = os.path.expanduser(raw)
            if not os.path.isfile(path):
                return None, f"{f['label']}: file not found\n{path}"
            tokens = [path]
        elif kind == "file_out":
            tokens = [os.path.expanduser(raw)]
        elif kind == "pairs":
            tokens = []
            for lineno, line in enumerate(raw.splitlines(), 1):
                line = line.strip()
                if not line or line.startswith(("#", ";")):
                    continue
                parts = re.split(r"[\s,;]+", line)
                if len(parts) != 2:
                    return None, (f"Line {lineno} of the address/value pairs must be "
                                  f"'address value' (got {len(parts)} items).")
                a, v = parse_num(parts[0]), parse_num(parts[1])
                if a is None or not (0 <= a <= 0x1FF):
                    return None, f"Line {lineno}: address must be 0-0x1FF."
                if v is None or not (0 <= v <= 0xFF):
                    return None, f"Line {lineno}: value must be 0-0xFF."
                tokens.extend([parts[0], parts[1]])
            if not tokens:
                return None, "Enter at least one address/value pair."
        else:
            tokens = [raw]

        if f.get("emit") == "flagval":
            argv.append(f["flag"])
        argv.extend(tokens)

    return argv, None


def auto_filename(spec, values, outdir, addr):
    token = spec["token"]
    stamp = time.strftime("%Y%m%d-%H%M%S")
    ext = ".bin"
    name = f"{token}_{addr}_{stamp}{ext}"
    return os.path.join(outdir, name)


# --------------------------------------------------------------------------
# Small UI helpers
# --------------------------------------------------------------------------

def find_exe():
    """Locate kw1281test: settings, gui/bin, repo root, dotnet build output, PATH."""
    root = os.path.dirname(APP_DIR)
    candidates = [DEFAULT_EXE, os.path.join(APP_DIR, "kw1281test.exe"),
                  os.path.join(root, "kw1281test.exe")]
    for tfm in ("net10.0", "net11.0"):
        for cfg in ("Debug", "Release"):
            candidates.append(os.path.join(root, "bin", cfg, tfm, "kw1281test.exe"))
    for c in candidates:
        if os.path.isfile(c):
            return c
    found = shutil.which("kw1281test")
    return found or DEFAULT_EXE


def addr_int(text):
    """The tool parses ADDRESS as hex, so '17' means 0x17. Returns int or None."""
    raw = str(text).split("\u2014")[0].strip().replace("_", "")
    if not raw:
        return None
    if raw.lower().startswith("0x"):
        raw = raw[2:]
    try:
        return int(raw, 16)
    except ValueError:
        return None


def addr_arg(text):
    """Normalize an address for the command line: hex digits only, no 0x prefix."""
    n = addr_int(text)
    if n is None:
        return str(text).strip()
    return f"{n:X}"


def hex_of(addr_text):
    n = addr_int(addr_text)
    return f"{n:02X}" if n is not None else str(addr_text)


class Tooltip:
    def __init__(self, widget, text):
        self.widget, self.text = widget, text
        self.tip = None
        widget.bind("<Enter>", self.show, add="+")
        widget.bind("<Leave>", self.hide, add="+")

    def show(self, _=None):
        if self.tip or not self.text:
            return
        x = self.widget.winfo_rootx() + 12
        y = self.widget.winfo_rooty() + self.widget.winfo_height() + 4
        self.tip = tk.Toplevel(self.widget)
        self.tip.wm_overrideredirect(True)
        self.tip.wm_geometry(f"+{x}+{y}")
        tk.Label(self.tip, text=self.text, bg="#26303c", fg=T["text"], font=("Segoe UI", 8),
                 justify="left", wraplength=360, padx=8, pady=5,
                 borderwidth=0).pack()

    def hide(self, _=None):
        if self.tip:
            self.tip.destroy()
            self.tip = None


class Button(tk.Label):
    """Flat clickable label styled as a button."""

    def __init__(self, master, text, command=None, bg=None, fg=None, hover=None,
                 padx=14, pady=7, font=FONT_B, width=None, anchor="center"):
        self._bg = bg or T["panel2"]
        self._hover = hover or T["border"]
        self._cmd = command
        self._enabled = True
        self._fg = fg or T["text"]
        super().__init__(master, text=text, bg=self._bg, fg=self._fg, font=font,
                         padx=padx, pady=pady, cursor="hand2", anchor=anchor,
                         width=width or 0)
        self.bind("<Button-1>", self._click)
        self.bind("<Enter>", lambda e: self._enabled and self.configure(bg=self._hover))
        self.bind("<Leave>", lambda e: self.configure(bg=self._bg))

    def _click(self, _=None):
        if self._enabled and self._cmd:
            self._cmd()

    def set_enabled(self, on):
        self._enabled = bool(on)
        self.configure(cursor="hand2" if on else "arrow")
        if not on:
            self.configure(bg=T["panel"], fg=T["dim"])
        else:
            self.configure(bg=self._bg, fg=self._fg)

    def set_text(self, text):
        self.configure(text=text)


class ScrollFrame(tk.Frame):
    """Vertically scrollable frame."""

    def __init__(self, master, bg=None):
        bg = bg or T["panel"]
        super().__init__(master, bg=bg)
        self.canvas = tk.Canvas(self, bg=bg, highlightthickness=0, bd=0)
        self.vsb = ttk.Scrollbar(self, orient="vertical", command=self.canvas.yview)
        self.canvas.configure(yscrollcommand=self.vsb.set)
        self.canvas.pack(side="left", fill="both", expand=True)
        self.vsb.pack(side="right", fill="y")
        self.inner = tk.Frame(self.canvas, bg=bg)
        self._win = self.canvas.create_window((0, 0), window=self.inner, anchor="nw")
        self.inner.bind("<Configure>", self._on_inner)
        self.canvas.bind("<Configure>", self._on_canvas)
        self._bind_wheel(self)

    def _on_inner(self, _=None):
        self.canvas.configure(scrollregion=self.canvas.bbox("all"))

    def _on_canvas(self, event):
        self.canvas.itemconfigure(self._win, width=event.width)

    def _bind_wheel(self, widget):
        widget.bind("<Enter>", lambda e: self.canvas.bind_all("<MouseWheel>", self._wheel), add="+")
        widget.bind("<Leave>", lambda e: self.canvas.unbind_all("<MouseWheel>"), add="+")

    def _wheel(self, event):
        self.canvas.yview_scroll(int(-event.delta / 120), "units")

    def set_height(self, height):
        self.configure(height=height)
        self.canvas.configure(height=height)


# --------------------------------------------------------------------------
# Application
# --------------------------------------------------------------------------

class App:
    def __init__(self, root):
        self.root = root
        self.settings = self.load_settings()
        self.exe = self.settings.get("exe") or find_exe()
        self.outdir = self.settings.get("outdir") or os.path.join(APP_DIR, "dumps")
        os.makedirs(self.outdir, exist_ok=True)

        self.current = None            # command spec
        self.field_vars = {}           # key -> tk variable
        self.field_widgets = []
        self.values_cache = {}         # command id -> {key: value}
        self.proc = None
        self.reader = None
        self.q = queue.Queue()
        self.running = False
        self.started_at = 0.0
        self.awaiting_input = False
        self.own_console = False
        self.pending_confirm = None

        self.port_var = tk.StringVar(value=self.settings.get("port", ""))
        self.baud_var = tk.StringVar(value=self.settings.get("baud", "10400"))
        self.addr_var = tk.StringVar(value=self.settings.get("address", "17"))
        self.search_var = tk.StringVar()
        self.outdir_var = tk.StringVar(value=self.outdir)
        self.autosave_var = tk.BooleanVar(value=self.settings.get("autosave_log", True))
        self.autoname_var = tk.BooleanVar(value=self.settings.get("auto_name", True))

        self.build_ui()
        self.refresh_ports(silent=True)
        self.select_command(self.settings.get("last_command", "readident"))
        self.root.protocol("WM_DELETE_WINDOW", self.on_close)
        self.root.after(80, self.pump)
        self.root.bind("<Control-Return>", lambda e: self.run())
        self.root.bind("<F5>", lambda e: self.refresh_ports())

    # ------------------------- settings -------------------------
    def load_settings(self):
        try:
            with open(SETTINGS_PATH, "r", encoding="utf-8") as fh:
                return json.load(fh)
        except Exception:
            return {}

    def save_settings(self):
        data = dict(self.settings)
        data.update({
            "exe": self.exe,
            "port": self.port_var.get(),
            "baud": self.baud_var.get(),
            "address": self.addr_var.get(),
            "outdir": self.outdir_var.get(),
            "autosave_log": bool(self.autosave_var.get()),
            "auto_name": bool(self.autoname_var.get()),
            "last_command": self.current["id"] if self.current else "readident",
        })
        try:
            with open(SETTINGS_PATH, "w", encoding="utf-8") as fh:
                json.dump(data, fh, indent=2)
        except Exception:
            pass
        self.settings = data

    # ------------------------- layout -------------------------
    def build_ui(self):
        root = self.root
        root.configure(bg=T["bg"])
        root.title(APP_NAME)
        root.geometry("1200x840")
        root.minsize(1000, 680)

        self.style = ttk.Style()
        try:
            self.style.theme_use("clam")
        except tk.TclError:
            pass
        self.style.configure("Treeview", background=T["panel"], fieldbackground=T["panel"],
                             foreground=T["text"], borderwidth=0, rowheight=25, font=FONT)
        self.style.map("Treeview", background=[("selected", T["sel"])],
                       foreground=[("selected", T["text"])])
        self.style.configure("Treeview.Heading", background=T["panel2"], foreground=T["dim"],
                             borderwidth=0, font=FONT_B)
        self.style.configure("TScrollbar", background=T["panel2"], troughcolor=T["bg"],
                             bordercolor=T["bg"], arrowcolor=T["dim"],
                             lightcolor=T["panel2"], darkcolor=T["panel2"])
        self.style.configure("TCombobox", fieldbackground=T["field"], background=T["panel2"],
                             foreground=T["text"], arrowcolor=T["dim"],
                             bordercolor=T["border"], lightcolor=T["panel2"],
                             darkcolor=T["panel2"], selectbackground=T["sel"],
                             selectforeground=T["text"])
        self.style.map("TCombobox", fieldbackground=[("readonly", T["field"])],
                       foreground=[("readonly", T["text"])])
        root.option_add("*TCombobox*Listbox.background", T["panel2"])
        root.option_add("*TCombobox*Listbox.foreground", T["text"])
        root.option_add("*TCombobox*Listbox.selectBackground", T["accent"])
        root.option_add("*TCombobox*Listbox.selectForeground", "#08111c")

        # header -------------------------------------------------
        head = tk.Frame(root, bg=T["bg"])
        head.grid(row=0, column=0, sticky="ew", padx=14, pady=(12, 6))
        head.columnconfigure(1, weight=1)

        tk.Label(head, text="KW1281", bg=T["bg"], fg=T["text"],
                 font=("Segoe UI Semibold", 15)).grid(row=0, column=0, sticky="w")
        tk.Label(head, text="VW diagnostics front-end for kw1281test", bg=T["bg"],
                 fg=T["dim"], font=FONT).grid(row=1, column=0, columnspan=2, sticky="w")

        exe_box = tk.Frame(head, bg=T["bg"])
        exe_box.grid(row=0, column=2, rowspan=2, sticky="e")
        self.exe_label = tk.Label(exe_box, text=self.short_exe(), bg=T["bg"], fg=T["dim"],
                                  font=("Segoe UI", 8))
        self.exe_label.pack(side="left", padx=(0, 8))
        Button(exe_box, "Choose exe", self.pick_exe, bg=T["panel2"], padx=10, pady=4,
               font=("Segoe UI", 8)).pack(side="left")
        self.dl_btn = Button(exe_box, "Get latest build", self.download_release,
                             bg=T["panel2"], padx=10, pady=4, font=("Segoe UI", 8))
        self.dl_btn.pack(side="left", padx=(6, 0))

        body = tk.Frame(root, bg=T["bg"])
        body.grid(row=1, column=0, sticky="nsew", padx=14, pady=(0, 12))
        root.rowconfigure(1, weight=1)
        root.columnconfigure(0, weight=1)
        body.columnconfigure(0, weight=0, minsize=322)
        body.columnconfigure(1, weight=1)
        body.rowconfigure(0, weight=1)

        self.build_left(body)
        self.build_right(body)

    def short_exe(self):
        if os.path.isfile(self.exe):
            return os.path.basename(self.exe) + "  ·  " + os.path.basename(os.path.dirname(self.exe))
        return "kw1281test not found"

    def build_left(self, parent):
        left = tk.Frame(parent, bg=T["panel"], highlightthickness=1,
                        highlightbackground=T["border"])
        left.grid(row=0, column=0, sticky="nsew", padx=(0, 12))
        left.columnconfigure(0, weight=1)
        left.rowconfigure(2, weight=1)

        # connection card
        conn = tk.Frame(left, bg=T["panel"], padx=12, pady=12)
        conn.grid(row=0, column=0, sticky="ew")
        conn.columnconfigure(1, weight=1)

        tk.Label(conn, text="CONNECTION", bg=T["panel"], fg=T["dim"],
                 font=("Segoe UI Semibold", 8)).grid(row=0, column=0, columnspan=3,
                                                     sticky="w", pady=(0, 8))

        tk.Label(conn, text="Port", bg=T["panel"], fg=T["text"], font=FONT).grid(
            row=1, column=0, sticky="w", pady=3)
        self.port_combo = ttk.Combobox(conn, textvariable=self.port_var, width=10,
                                       font=FONT, values=[])
        self.port_combo.grid(row=1, column=1, sticky="ew", padx=(8, 6), pady=3)
        Button(conn, "⟳", self.refresh_ports, padx=8, pady=2).grid(row=1, column=2, sticky="e")

        tk.Label(conn, text="Baud", bg=T["panel"], fg=T["text"], font=FONT).grid(
            row=2, column=0, sticky="w", pady=3)
        ttk.Combobox(conn, textvariable=self.baud_var, width=10, font=FONT,
                     values=BAUDS).grid(row=2, column=1, columnspan=2, sticky="ew",
                                        padx=(8, 0), pady=3)

        tk.Label(conn, text="Address", bg=T["panel"], fg=T["text"], font=FONT).grid(
            row=3, column=0, sticky="w", pady=3)
        self.addr_combo = ttk.Combobox(
            conn, textvariable=self.addr_var, width=10, font=FONT,
            values=[f"{a} — {ADDRESS_NAMES[a]}" for a in ADDRESSES])
        self.addr_combo.grid(row=3, column=1, columnspan=2, sticky="ew", padx=(8, 0), pady=3)

        self.port_hint = tk.Label(conn, text="", bg=T["panel"], fg=T["dim"],
                                  font=("Segoe UI", 8), anchor="w", justify="left")
        self.port_hint.grid(row=4, column=0, columnspan=3, sticky="ew", pady=(6, 0))

        # command search + tree
        mid = tk.Frame(left, bg=T["panel"], padx=12)
        mid.grid(row=1, column=0, sticky="ew")
        mid.columnconfigure(0, weight=1)

        tk.Label(mid, text="COMMAND", bg=T["panel"], fg=T["dim"],
                 font=("Segoe UI Semibold", 8)).grid(row=0, column=0, sticky="w",
                                                     pady=(6, 6))
        search_wrap = tk.Frame(mid, bg=T["field"], highlightthickness=1,
                               highlightbackground=T["border"])
        search_wrap.grid(row=1, column=0, sticky="ew", pady=(0, 8))
        tk.Label(search_wrap, text="⌕", bg=T["field"], fg=T["dim"], font=FONT).pack(side="left",
                                                                                   padx=(6, 2))
        self.search_entry = tk.Entry(search_wrap, textvariable=self.search_var, bg=T["field"],
                                     fg=T["text"], insertbackground=T["text"], bd=0,
                                     font=FONT)
        self.search_entry.pack(side="left", fill="x", expand=True, padx=2, pady=5)
        self.search_var.trace_add("write", lambda *a: self.populate_tree())

        tree_wrap = tk.Frame(left, bg=T["panel"])
        tree_wrap.grid(row=2, column=0, sticky="nsew", padx=12, pady=(0, 8))
        tree_wrap.rowconfigure(0, weight=1)
        tree_wrap.columnconfigure(0, weight=1)
        left.rowconfigure(2, weight=1)

        self.tree = ttk.Treeview(tree_wrap, show="tree", selectmode="browse")
        self.tree.grid(row=0, column=0, sticky="nsew")
        tsb = ttk.Scrollbar(tree_wrap, orient="vertical", command=self.tree.yview)
        tsb.grid(row=0, column=1, sticky="ns")
        self.tree.configure(yscrollcommand=tsb.set)
        self.tree.tag_configure("group", foreground=T["dim"])
        self.tree.tag_configure("danger", foreground="#ff9d9d")
        self.tree.tag_configure("bench", foreground="#f2c56b")
        self.tree.bind("<<TreeviewSelect>>", self.on_tree_select)

        # output folder row
        out = tk.Frame(left, bg=T["panel"], padx=12, pady=10)
        out.grid(row=3, column=0, sticky="ew")
        out.columnconfigure(1, weight=1)
        tk.Label(out, text="Output folder", bg=T["panel"], fg=T["dim"],
                 font=("Segoe UI", 8)).grid(row=0, column=0, sticky="w")
        tk.Entry(out, textvariable=self.outdir_var, bg=T["field"], fg=T["text"], bd=0,
                 insertbackground=T["text"], font=("Segoe UI", 8)).grid(
            row=1, column=0, columnspan=2, sticky="ew", pady=(3, 6), ipady=3)
        tk.Frame(out, bg=T["border"], height=1).grid(row=2, column=0, columnspan=3, sticky="ew")
        row2 = tk.Frame(out, bg=T["panel"])
        row2.grid(row=3, column=0, columnspan=3, sticky="ew", pady=(8, 0))
        self.mk_check(row2, "Auto-name dumps", self.autoname_var).pack(side="left")
        Button(row2, "Open folder", self.open_outdir, padx=8, pady=3,
               font=("Segoe UI", 8)).pack(side="right")

    def mk_check(self, parent, text, var):
        return tk.Checkbutton(parent, text=text, variable=var, bg=T["panel"], fg=T["text"],
                              activebackground=T["panel"], activeforeground=T["text"],
                              selectcolor=T["field"], highlightthickness=0, bd=0,
                              font=("Segoe UI", 8), cursor="hand2", anchor="w")

    def build_right(self, parent):
        right = tk.Frame(parent, bg=T["bg"])
        right.grid(row=0, column=1, sticky="nsew")
        right.columnconfigure(0, weight=1)
        right.rowconfigure(2, weight=1)

        # command header
        head = tk.Frame(right, bg=T["panel"], padx=14, pady=12,
                        highlightthickness=1, highlightbackground=T["border"])
        head.grid(row=0, column=0, sticky="ew")
        head.columnconfigure(0, weight=1)

        self.cmd_title = tk.Label(head, text="", bg=T["panel"], fg=T["text"], font=FONT_TITLE,
                                  anchor="w")
        self.cmd_title.grid(row=0, column=0, sticky="w")
        self.cmd_badge = tk.Label(head, text="", bg=T["panel2"], fg=T["dim"],
                                  font=("Consolas", 8), padx=8, pady=2)
        self.cmd_badge.grid(row=0, column=1, sticky="e")
        self.cmd_note = tk.Label(head, text="", bg=T["panel"], fg=T["dim"], font=FONT,
                                 anchor="w", justify="left", wraplength=760)
        self.cmd_note.grid(row=1, column=0, columnspan=2, sticky="ew", pady=(6, 0))

        # parameters + action bar, stacked in one column so the log keeps the rest
        self.stack = tk.Frame(right, bg=T["bg"])
        self.stack.grid(row=1, column=0, sticky="ew")
        self.stack.columnconfigure(0, weight=1)

        self.param_card = tk.Frame(self.stack, bg=T["panel"], highlightthickness=1,
                                   highlightbackground=T["border"])
        self.param_card.grid(row=0, column=0, sticky="ew", pady=(10, 0))
        self.param_card.columnconfigure(0, weight=1)
        self.param_wrap = ScrollFrame(self.param_card, bg=T["panel"])
        self.param_wrap.configure(height=196)
        self.param_wrap.grid(row=0, column=0, sticky="ew", padx=2, pady=2)
        self.param_wrap.grid_propagate(False)
        self.param_wrap.pack_propagate(False)
        self.params = self.param_wrap.inner

        action = tk.Frame(self.stack, bg=T["panel"], padx=14, pady=10,
                          highlightthickness=1, highlightbackground=T["border"])
        action.grid(row=1, column=0, sticky="ew", pady=(10, 0))
        action.columnconfigure(0, weight=1)

        preview_wrap = tk.Frame(action, bg=T["field"], highlightthickness=1,
                                highlightbackground=T["border"])
        preview_wrap.grid(row=0, column=0, sticky="ew")
        preview_wrap.columnconfigure(0, weight=1)
        self.preview = tk.Entry(preview_wrap, bg=T["field"], fg=T["accent"], bd=0,
                                font=("Consolas", 9), insertbackground=T["accent"],
                                readonlybackground=T["field"], state="readonly")
        self.preview.grid(row=0, column=0, sticky="ew", padx=8, pady=6)

        btns = tk.Frame(action, bg=T["panel"])
        btns.grid(row=1, column=0, sticky="ew", pady=(10, 0))
        self.run_btn = Button(btns, "▶  Run", self.run, bg=T["accent"], fg="#08131f",
                              hover="#79baff", padx=22, pady=8,
                              font=("Segoe UI Semibold", 10))
        self.run_btn.pack(side="left")
        self.stop_btn = Button(btns, "■  Stop", self.stop, bg="#3a2226", fg="#ff9d9d",
                               hover="#4d2b30", padx=16, pady=8)
        self.stop_btn.pack(side="left", padx=(8, 0))
        self.stop_btn.set_enabled(False)

        Button(btns, "Copy command", self.copy_command, padx=12, pady=8,
               font=("Segoe UI", 8)).pack(side="left", padx=(8, 0))
        Button(btns, "Save log", self.save_log, padx=12, pady=8,
               font=("Segoe UI", 8)).pack(side="left", padx=(6, 0))
        Button(btns, "Clear", self.clear_log, padx=12, pady=8,
               font=("Segoe UI", 8)).pack(side="left", padx=(6, 0))
        self.mk_check(btns, "Auto-save log", self.autosave_var).pack(side="right")

        # interaction strip (actuator test)
        self.input_bar = tk.Frame(action, bg="#2a2314", padx=10, pady=6)
        self.input_bar.columnconfigure(0, weight=1)
        self.input_label = tk.Label(self.input_bar, text="Waiting for input",
                                    bg="#2a2314", fg=T["warn"], font=FONT_B, anchor="w")
        self.input_label.grid(row=0, column=0, sticky="w")
        Button(self.input_bar, "Next actuator  (N)", lambda: self.send_input("N"),
               bg="#4a3d1c", fg=T["text"], hover="#5d4d24", padx=12, pady=5,
               font=("Segoe UI", 8)).grid(row=0, column=1, padx=(8, 6))
        Button(self.input_bar, "Quit  (Q)", lambda: self.send_input("Q"),
               bg="#4a3d1c", fg=T["text"], hover="#5d4d24", padx=12, pady=5,
               font=("Segoe UI", 8)).grid(row=0, column=2)

        # log
        log_card = tk.Frame(right, bg=T["panel"], highlightthickness=1,
                            highlightbackground=T["border"])
        log_card.grid(row=2, column=0, sticky="nsew", pady=(10, 0))
        log_card.rowconfigure(1, weight=1)
        log_card.columnconfigure(0, weight=1)

        log_head = tk.Frame(log_card, bg=T["panel"], padx=12, pady=8)
        log_head.grid(row=0, column=0, columnspan=2, sticky="ew")
        tk.Label(log_head, text="OUTPUT", bg=T["panel"], fg=T["dim"],
                 font=("Segoe UI Semibold", 8)).pack(side="left")

        self.log = tk.Text(log_card, bg="#080b10", fg=T["text"], bd=0, font=MONO,
                           wrap="word", padx=12, pady=8, insertbackground=T["text"],
                           state="disabled", selectbackground=T["sel"])
        self.log.grid(row=1, column=0, sticky="nsew")
        lsb = ttk.Scrollbar(log_card, orient="vertical", command=self.log.yview)
        lsb.grid(row=1, column=1, sticky="ns")
        self.log.configure(yscrollcommand=lsb.set)
        self.log.tag_configure("err", foreground=T["err"])
        self.log.tag_configure("warn", foreground=T["warn"])
        self.log.tag_configure("ok", foreground=T["ok"])
        self.log.tag_configure("dim", foreground=T["dim"])
        self.log.tag_configure("run", foreground=T["accent"], font=("Consolas", 9, "bold"))
        self.log.tag_configure("mono", foreground="#b9c7d8")

        # status bar
        status = tk.Frame(self.root, bg=T["bg"])
        status.grid(row=2, column=0, sticky="ew", padx=16, pady=(0, 8))
        status.columnconfigure(1, weight=1)
        self.status_dot = tk.Label(status, text="●", bg=T["bg"], fg=T["dim"], font=("Segoe UI", 8))
        self.status_dot.grid(row=0, column=0, sticky="w")
        self.status = tk.Label(status, text="Idle", bg=T["bg"], fg=T["dim"],
                               font=("Segoe UI", 8), anchor="w")
        self.status.grid(row=0, column=1, sticky="w", padx=(6, 0))
        self.elapsed_label = tk.Label(status, text="", bg=T["bg"], fg=T["dim"],
                                      font=("Consolas", 8))
        self.elapsed_label.grid(row=0, column=2, sticky="e")

        self.populate_tree()

    # ------------------------- ports -------------------------
    def list_serial_ports(self):
        ports = []
        if os.name == "nt":
            try:
                import winreg
                key = winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE,
                                     r"HARDWARE\DEVICEMAP\SERIALCOMM")
                i = 0
                while True:
                    try:
                        _name, value, _type = winreg.EnumValue(key, i)
                    except OSError:
                        break
                    ports.append(str(value))
                    i += 1
                winreg.CloseKey(key)
            except Exception:
                pass
        else:
            import glob
            ports = sorted(glob.glob("/dev/ttyUSB*") + glob.glob("/dev/ttyACM*") +
                           glob.glob("/dev/cu.*"))
        seen, out = set(), []
        for p in ports:
            if p not in seen:
                seen.add(p)
                out.append(p)
        return sorted(out, key=lambda s: (len(s), s))

    def refresh_ports(self, silent=False):
        ports = self.list_serial_ports()
        self.port_combo.configure(values=ports)
        if ports and not self.port_var.get():
            self.port_var.set(ports[0])
        if ports:
            self.port_hint.configure(
                text="Detected: " + ", ".join(ports), fg=T["dim"])
        else:
            self.port_hint.configure(
                text="No COM ports detected — plug in the KKL cable, then press ⟳",
                fg=T["warn"])
        if not silent:
            self.set_status(f"{len(ports)} port(s) found" if ports else "No ports found")

    def download_release(self):
        """Fetch the latest Windows build from GitHub into gui/bin (keeps binaries out of git)."""
        if self.running:
            return
        self.dl_btn.set_enabled(False)
        self.dl_btn.set_text("Downloading…")
        self.set_status("Fetching latest release…", T["warn"])

        def work():
            try:
                api = "https://api.github.com/repos/gmenounos/kw1281test/releases/latest"
                req = urllib.request.Request(api, headers={"User-Agent": APP_NAME})
                with urllib.request.urlopen(req, timeout=30) as resp:
                    release = json.loads(resp.read().decode("utf-8"))
                asset = next((a for a in release.get("assets", [])
                              if "Windows.zip" in a["name"] and "DotNet" not in a["name"]),
                             None)
                if not asset:
                    raise RuntimeError("no Windows zip in the latest release")
                dest = os.path.join(APP_DIR, "bin")
                os.makedirs(dest, exist_ok=True)
                archive = os.path.join(dest, asset["name"])
                req = urllib.request.Request(asset["browser_download_url"],
                                             headers={"User-Agent": APP_NAME})
                with urllib.request.urlopen(req, timeout=120) as resp, \
                        open(archive, "wb") as fh:
                    shutil.copyfileobj(resp, fh)
                with zipfile.ZipFile(archive) as zf:
                    zf.extractall(dest)
                os.remove(archive)
                exe = next((os.path.join(dest, n) for n in os.listdir(dest)
                            if n.lower().endswith(".exe")), None)
                if not exe:
                    raise RuntimeError("archive did not contain an .exe")
                self.root.after(0, lambda: self._release_ready(exe, release.get("tag_name", "?")))
            except Exception as exc:
                self.root.after(0, lambda e=exc: self._release_failed(e))

        threading.Thread(target=work, daemon=True).start()

    def _release_ready(self, exe, tag):
        self.exe = exe
        self.exe_label.configure(text=self.short_exe())
        self.dl_btn.set_enabled(True)
        self.dl_btn.set_text("Get latest build")
        self.save_settings()
        self.set_status(f"kw1281test {tag} downloaded", T["ok"])
        self.append_log(f"Downloaded kw1281test {tag} → {exe}\n", "ok")

    def _release_failed(self, exc):
        self.dl_btn.set_enabled(True)
        self.dl_btn.set_text("Get latest build")
        self.set_status("Download failed", T["err"])
        messagebox.showerror(APP_NAME, f"Could not download kw1281test:\n{exc}\n\n"
                                       "Download the Windows zip from the Releases page and "
                                       "use 'Choose exe'.")

    def pick_exe(self):
        path = filedialog.askopenfilename(
            title="Select kw1281test.exe",
            filetypes=[("Executable", "*.exe"), ("All files", "*.*")],
            initialdir=os.path.dirname(self.exe) if os.path.isdir(os.path.dirname(self.exe)) else APP_DIR)
        if path:
            self.exe = path
            self.exe_label.configure(text=self.short_exe())
            self.save_settings()

    def open_outdir(self):
        path = self.outdir_var.get() or self.outdir
        os.makedirs(path, exist_ok=True)
        try:
            os.startfile(path)  # noqa: S606 - Windows
        except Exception:
            messagebox.showinfo(APP_NAME, path)

    # ------------------------- command tree -------------------------
    def populate_tree(self):
        query = self.search_var.get().strip().lower()
        sel = self.current["id"] if self.current else None
        self.tree.delete(*self.tree.get_children())

        for group in GROUP_ORDER:
            cmds = [c for c in CMDS if c["group"] == group]
            if query:
                cmds = [c for c in cmds
                        if query in c["title"].lower() or query in c["token"].lower()]
            if not cmds:
                continue
            gid = f"g:{group}"
            self.tree.insert("", "end", iid=gid, text=group.upper(), open=True,
                             tags=("group",))
            for c in cmds:
                tag = c.get("risk")
                tags = (tag,) if tag in ("danger", "bench") else ()
                self.tree.insert(gid, "end", iid=c["id"], text="  " + c["title"], tags=tags)

        if query:
            for gid in self.tree.get_children():
                self.tree.item(gid, open=True)

        if sel and self.tree.exists(sel):
            self.tree.selection_set(sel)
            self.tree.see(sel)

    def on_tree_select(self, _=None):
        sel = self.tree.selection()
        if not sel or sel[0].startswith("g:"):
            return
        self.select_command(sel[0])

    def select_command(self, cid):
        spec = CMD_BY_ID.get(cid)
        if not spec:
            return
        if self.current and self.current["id"] in self.values_cache:
            pass
        self.stash_values()
        self.current = spec
        self.rebuild_params()
        self.update_preview()

    def stash_values(self):
        if not self.current:
            return
        self.values_cache[self.current["id"]] = {
            k: (v.get() if hasattr(v, "get") else v) for k, v in self.field_vars.items()
        }

    def rebuild_params(self):
        for w in self.params.winfo_children():
            w.destroy()
        self.field_vars = {}
        self.field_widgets = []
        spec = self.current

        self.cmd_title.configure(text=spec["title"])
        self.cmd_badge.configure(text=spec["token"])
        notes = []
        if spec.get("note"):
            notes.append(spec["note"])
        risk = spec.get("risk")
        if risk == "danger":
            notes.append("WRITE OPERATION — a wrong address or value can brick a module.")
        elif risk == "bench":
            notes.append("Bench-only procedure: it patches running controller code.")
        self.cmd_note.configure(text="   ".join(notes))
        self.cmd_note.grid() if notes else self.cmd_note.grid_remove()

        if not spec["fields"]:
            tk.Label(self.params, text="No parameters — this command only needs the "
                                       "port, baud and address above.",
                     bg=T["panel"], fg=T["dim"], font=FONT, anchor="w").grid(
                row=0, column=0, columnspan=3, sticky="w", padx=14, pady=18)
            self.param_wrap.set_height(78)
            return

        saved = self.values_cache.get(spec["id"], {})
        self.params.columnconfigure(1, weight=1)

        self.rebuild_notes = []
        for i, f in enumerate(spec["fields"]):
            key = f["key"]
            kind = f["kind"]
            value = saved.get(key, f.get("default", ""))

            tk.Label(self.params, text=f["label"], bg=T["panel"], fg=T["text"],
                     font=FONT, anchor="w").grid(row=i * 2, column=0, sticky="w",
                                                 padx=(14, 10), pady=(9, 0))

            if kind == "check":
                var = tk.BooleanVar(value=bool(saved.get(key, f.get("default", False))))
                cb = tk.Checkbutton(self.params, text="enabled", variable=var,
                                    bg=T["panel"], fg=T["text"], activebackground=T["panel"],
                                    activeforeground=T["text"], selectcolor=T["field"],
                                    highlightthickness=0, bd=0, font=FONT, cursor="hand2",
                                    anchor="w")
                cb.grid(row=i * 2, column=1, columnspan=2, sticky="w", pady=(9, 0))
                var.trace_add("write", lambda *a: self.update_preview())
            elif kind == "choice":
                var = tk.StringVar(value=value or f["choices"][0])
                ttk.Combobox(self.params, textvariable=var, values=f["choices"],
                             state="readonly", font=FONT, width=14).grid(
                    row=i * 2, column=1, sticky="w", pady=(9, 0))
                var.trace_add("write", lambda *a: self.update_preview())
            elif kind == "pairs":
                wrap = tk.Frame(self.params, bg=T["field"], highlightthickness=1,
                                highlightbackground=T["border"])
                wrap.grid(row=i * 2, column=1, columnspan=2, sticky="ew",
                          padx=(0, 14), pady=(9, 0))
                txt = tk.Text(wrap, height=4, bg=T["field"], fg=T["text"], bd=0,
                              font=("Consolas", 9), insertbackground=T["text"],
                              padx=8, pady=6, wrap="none")
                txt.pack(fill="both", expand=True)
                txt.insert("1.0", value or "0x10 0x8A")
                txt.bind("<KeyRelease>", lambda e: self.update_preview())
                self.field_vars[key] = txt
                self.field_widgets.append(txt)
                if f.get("hint"):
                    tk.Label(self.params, text=f["hint"], bg=T["panel"], fg=T["dim"],
                             font=("Segoe UI", 8), anchor="w").grid(
                        row=i * 2 + 1, column=1, columnspan=2, sticky="w", pady=(2, 4))
                continue
            elif kind == "file_in":
                var = tk.StringVar(value=value)
                rowf = tk.Frame(self.params, bg=T["panel"])
                rowf.grid(row=i * 2, column=1, columnspan=2, sticky="ew",
                          padx=(0, 14), pady=(9, 0))
                rowf.columnconfigure(0, weight=1)
                self.mk_entry(rowf, var)
                Button(rowf, "Browse…", lambda v=var: self.browse_open(v), padx=10, pady=4,
                       font=("Segoe UI", 8)).grid(row=0, column=1, padx=(6, 0))
                var.trace_add("write", lambda *a: self.update_preview())
            else:  # int / file_out
                var = tk.StringVar(value=value)
                rowf = tk.Frame(self.params, bg=T["panel"])
                rowf.grid(row=i * 2, column=1, columnspan=2, sticky="ew",
                          padx=(0, 14), pady=(9, 0))
                rowf.columnconfigure(0, weight=1)
                self.mk_entry(rowf, var)
                if kind == "file_out":
                    Button(rowf, "Browse…", lambda v=var: self.browse_save(v), padx=10,
                           pady=4, font=("Segoe UI", 8)).grid(row=0, column=1, padx=(6, 0))
                elif f.get("required"):
                    tk.Label(rowf, text="required", bg=T["panel"], fg=T["dim"],
                             font=("Segoe UI", 7)).grid(row=0, column=1, padx=(8, 0))
                var.trace_add("write", lambda *a: self.update_preview())

            if f.get("hint"):
                tk.Label(self.params, text=f["hint"], bg=T["panel"], fg=T["dim"],
                         font=("Segoe UI", 8), anchor="w", justify="left",
                         wraplength=680).grid(row=i * 2 + 1, column=1, columnspan=2,
                                              sticky="w", padx=(0, 14), pady=(2, 0))

            self.field_vars[key] = var

        rows = len(spec["fields"]) * 2 + 1
        self.params.rowconfigure(rows, minsize=8)
        self.root.update_idletasks()
        wanted = self.params.winfo_reqheight() + 10
        self.param_wrap.set_height(max(78, min(wanted, 258)))

    def mk_entry(self, parent, var):
        wrap = tk.Frame(parent, bg=T["field"], highlightthickness=1,
                        highlightbackground=T["border"])
        wrap.grid(row=0, column=0, sticky="ew")
        wrap.columnconfigure(0, weight=1)
        e = tk.Entry(wrap, textvariable=var, bg=T["field"], fg=T["text"], bd=0,
                     font=MONO, insertbackground=T["text"])
        e.grid(row=0, column=0, sticky="ew", padx=8, pady=6)
        return e

    def browse_open(self, var):
        path = filedialog.askopenfilename(
            title="Select image file",
            initialdir=self.outdir_var.get() or self.outdir,
            filetypes=[("Binary image", "*.bin"), ("All files", "*.*")])
        if path:
            var.set(path)

    def browse_save(self, var):
        path = filedialog.asksaveasfilename(
            title="Save dump as",
            initialdir=self.outdir_var.get() or self.outdir,
            defaultextension=".bin",
            filetypes=[("Binary image", "*.bin"), ("All files", "*.*")])
        if path:
            var.set(path)

    # ------------------------- preview / run -------------------------
    def current_values(self):
        vals = {}
        for k, v in self.field_vars.items():
            vals[k] = v.get("1.0", "end-1c") if isinstance(v, tk.Text) else v.get()
        return vals

    def effective_values(self):
        """Values with automatic dump filenames filled in."""
        vals = self.current_values()
        if not self.current or not self.autoname_var.get():
            return vals
        outdir = self.outdir_var.get() or self.outdir
        for f in self.current["fields"]:
            if f["kind"] == "file_out" and not str(vals.get(f["key"], "")).strip():
                vals[f["key"]] = auto_filename(self.current, vals, outdir,
                                               hex_of(self.addr_var.get()))
        return vals

    def command_line(self, for_run=True):
        if not self.current:
            return "", None
        vals = self.effective_values() if for_run else self.current_values()
        addr = self.addr_var.get().split("\u2014")[0].strip()
        argv, err = build_argv(self.current, vals, self.port_var.get().split()[0]
                               if self.port_var.get() else "",
                               self.baud_var.get(), addr)
        if err:
            partial = " ".join([self.exe, str(self.port_var.get()), self.baud_var.get(), addr,
                                self.current["token"]])
            return partial, err
        return " ".join([self.exe] + argv), None

    def update_preview(self):
        line, err = self.command_line(for_run=False)
        self.preview.configure(state="normal")
        self.preview.delete(0, "end")
        self.preview.insert(0, line)
        self.preview.configure(state="readonly")
        self.preview.configure(fg=T["err"] if err and self.current_values() and any(
            str(v).strip() for v in self.current_values().values()) else T["accent"])

    def copy_command(self):
        line, _ = self.command_line(for_run=True)
        self.root.clipboard_clear()
        self.root.clipboard_append(line)
        self.set_status("Command copied to clipboard")

    def run(self):
        if self.running:
            return
        if not os.path.isfile(self.exe):
            messagebox.showerror(APP_NAME,
                                 "kw1281test.exe not found.\n\nPoint the app at your build "
                                 "with 'Choose exe'.")
            return
        if not self.list_serial_ports() and not self.port_var.get().strip():
            messagebox.showerror(APP_NAME,
                                 "No serial port selected.\n\nPlug in the KKL cable and press "
                                 "the refresh arrow, or type the port (e.g. COM3).")
            return

        line, err = self.command_line(for_run=True)
        if err:
            messagebox.showerror(APP_NAME, err)
            return

        self.stash_values()
        spec = self.current
        if spec.get("risk") == "danger":
            if not messagebox.askyesno(
                    APP_NAME,
                    f"{spec['title']}\n\n{spec['token']} writes to the controller.\n"
                    "A wrong address, value or image can leave the module unusable.\n\n"
                    "Double-check the parameters and continue?",
                    icon="warning", default="no"):
                return
        if spec.get("risk") == "bench":
            if not messagebox.askyesno(
                    APP_NAME,
                    f"{spec['title']}\n\n{spec['token']} patches running controller code "
                    "(bench use only).\nPower-cycle the cluster if it wedges.\n\nContinue?",
                    icon="warning", default="no"):
                return

        argv = self.exe_argv(line)
        self.start_process(argv, spec)
        self.save_settings()

    def exe_argv(self, line):
        # Use the argv we validated, not the preview string (paths may contain spaces).
        addr = self.addr_var.get().split("\u2014")[0].strip()
        vals = self.effective_values()
        built, _err = build_argv(self.current, vals, self.port_var.get().split()[0],
                                 self.baud_var.get(), addr)
        return [self.exe] + built

    def start_process(self, argv, spec):
        self.clear_log()
        self.running = True
        self.awaiting_input = False
        self.first_output = False
        self.input_bar.grid_remove()
        self.started_at = time.monotonic()
        self.run_btn.set_enabled(False)
        self.stop_btn.set_enabled(True)
        self.set_status("Starting…", T["warn"])
        self.append_log("$ " + " ".join(f'"{a}"' if " " in a else a for a in argv) + "\n", "run")
        self.append_log("-" * 92 + "\n", "dim")

        creation = 0
        stdin = subprocess.PIPE
        stdout = subprocess.PIPE
        self.own_console = bool(spec.get("needs_console"))
        if os.name == "nt":
            if self.own_console:
                creation = subprocess.CREATE_NEW_CONSOLE
                stdin = None
                stdout = None
            else:
                creation = subprocess.CREATE_NO_WINDOW

        try:
            self.proc = subprocess.Popen(
                argv, stdin=stdin, stdout=stdout,
                stderr=subprocess.STDOUT if stdout else None,
                cwd=APP_DIR,
                bufsize=0, creationflags=creation)
        except Exception as exc:
            self.running = False
            self.run_btn.set_enabled(True)
            self.stop_btn.set_enabled(False)
            messagebox.showerror(APP_NAME, f"Could not start kw1281test:\n{exc}")
            self.set_status("Failed to start", T["err"])
            return

        self.root.after(6000, self.slow_start_hint)

        if self.own_console:
            self.first_output = True
            self.append_log("Launched in its own console window — output appears there.\n",
                            "warn")
            self.append_log("Close that window or press Stop when finished.\n", "dim")
            self.reader = None
        else:
            self.reader = threading.Thread(target=self._read_stream, args=(self.proc,),
                                           daemon=True)
            self.reader.start()

        self.tick()

    def _read_stream(self, proc):
        buf = b""
        while True:
            chunk = proc.stdout.read(4096)
            if not chunk:
                break
            buf += chunk
            while b"\n" in buf:
                raw, buf = buf.split(b"\n", 1)
                self.q.put(("line", self.decode(raw)))
            if len(buf) > 8192:
                self.q.put(("line", self.decode(buf)))
                buf = b""
        if buf:
            self.q.put(("line", self.decode(buf)))
        proc.wait()
        self.q.put(("done", proc.returncode))

    @staticmethod
    def decode(raw):
        raw = raw.rstrip(b"\r")
        for enc in ("utf-8", "cp1250", "cp437"):
            try:
                return raw.decode(enc) + "\n"
            except UnicodeDecodeError:
                continue
        return raw.decode("latin-1", "replace") + "\n"

    # ------------------------- process lifecycle -------------------------
    def tick(self):
        if not self.running:
            return
        elapsed = int(time.monotonic() - self.started_at)
        self.elapsed_label.configure(text=f"{elapsed // 60:02d}:{elapsed % 60:02d}")
        self.root.after(1000, self.tick)

    def pump(self):
        try:
            while True:
                kind, payload = self.q.get_nowait()
                if kind == "line":
                    self.handle_line(payload)
                elif kind == "done":
                    self.finish(payload)
        except queue.Empty:
            pass
        except Exception:
            pass
        self.root.after(80, self.pump)

    def handle_line(self, line):
        self.first_output = True
        text = line.rstrip("\n")
        tag = "mono"
        low = text.lower()
        if any(k in low for k in ("error", "failed", "unable", "exception", "not found",
                                  "invalid", "timed out")):
            tag = "err"
        elif any(k in low for k in ("retry", "retrying", "warning", "warn", "bench use",
                                    "must be", "ignoring")):
            tag = "warn"
        elif any(k in low for k in ("success", "done", "wrote", "verified", "ok ")):
            tag = "ok"
        elif text.startswith(("KW1281Test", "Version", "Command Line", "OSVersion",
                              ".NET Version", "Culture")):
            tag = "dim"

        if "WAITING_FOR_INPUT" in text:
            self.awaiting_input = True
            self.input_bar.grid(row=2, column=0, sticky="ew", pady=(8, 0))
            self.input_label.configure(text="Actuator test paused — send N for the next "
                                            "actuator, Q to stop.")
            self.set_status("Waiting for your choice", T["warn"])
            return

        self.append_log(text + "\n", tag)

    def slow_start_hint(self):
        if self.running and not self.first_output:
            self.set_status("Waiting for kw1281test to start…", T["warn"])
            self.append_log("[still starting — the single-file exe can take ~30s to launch "
                            "while Windows scans it]\n", "dim")

    def finish(self, code):
        self.running = False
        self.run_btn.set_enabled(True)
        self.stop_btn.set_enabled(False)
        self.input_bar.grid_remove()
        self.awaiting_input = False
        elapsed = int(time.monotonic() - self.started_at)
        self.elapsed_label.configure(text=f"{elapsed // 60:02d}:{elapsed % 60:02d}")

        if code == 0:
            self.set_status(f"Finished — exit code 0 ({elapsed}s)", T["ok"])
            self.append_log(f"\n[exit 0 after {elapsed}s]\n", "ok")
        else:
            self.set_status(f"Finished with errors — exit code {code}", T["err"])
            self.append_log(f"\n[exit {code} after {elapsed}s]\n", "err")

        if self.autosave_var.get():
            self.autosave_log()

        # The tool prints the ports it can actually see; keep the dropdown honest.
        found = re.findall(r"Available ports:\s*(.+)", self.log.get("1.0", "end"))
        if found:
            ports = [p.strip() for p in found[-1].split(",") if p.strip()]
            if ports:
                self.port_combo.configure(values=ports)
                self.port_hint.configure(text="Tool sees: " + ", ".join(ports), fg=T["dim"])

    def stop(self):
        if not self.proc or not self.running:
            return
        if not messagebox.askyesno(
                APP_NAME,
                "Stop kw1281test now?\n\nA dump that is interrupted may leave the "
                "controller mid-session — power-cycle it before the next run.",
                icon="warning", default="no"):
            return
        self.set_status("Stopping…", T["warn"])
        try:
            self.proc.terminate()
        except Exception:
            pass
        self.root.after(1500, self._force_kill)

    def _force_kill(self):
        if self.proc and self.proc.poll() is None:
            try:
                self.proc.kill()
            except Exception:
                pass

    def send_input(self, text):
        if not self.awaiting_input or not self.proc or not self.proc.stdin:
            return
        try:
            self.proc.stdin.write((text + "\n").encode())
            self.proc.stdin.flush()
            self.append_log(f"> {text}\n", "run")
        except Exception as exc:
            self.append_log(f"Could not send input: {exc}\n", "err")
        self.awaiting_input = False
        self.input_bar.grid_remove()
        self.set_status("Running…", T["warn"])

    # ------------------------- log -------------------------
    def append_log(self, text, tag="mono"):
        self.log.configure(state="normal")
        self.log.insert("end", text, tag)
        self.log.see("end")
        self.log.configure(state="disabled")

    def clear_log(self):
        self.log.configure(state="normal")
        self.log.delete("1.0", "end")
        self.log.configure(state="disabled")

    def save_log(self):
        spec = self.current["token"] if self.current else "kw1281"
        default = os.path.join(self.outdir_var.get() or self.outdir,
                               f"{spec}_{time.strftime('%Y%m%d-%H%M%S')}.log")
        path = filedialog.asksaveasfilename(
            title="Save log", initialdir=os.path.dirname(default),
            initialfile=os.path.basename(default),
            defaultextension=".log", filetypes=[("Log file", "*.log"), ("Text", "*.txt")])
        if not path:
            return
        try:
            with open(path, "w", encoding="utf-8") as fh:
                fh.write(self.log.get("1.0", "end-1c"))
            self.set_status(f"Log saved: {os.path.basename(path)}", T["ok"])
        except Exception as exc:
            messagebox.showerror(APP_NAME, f"Could not save log:\n{exc}")

    def autosave_log(self):
        outdir = self.outdir_var.get() or self.outdir
        folder = os.path.join(outdir, "logs")
        try:
            os.makedirs(folder, exist_ok=True)
            token = self.current["token"] if self.current else "kw1281"
            name = f"{token}_{hex_of(self.addr_var.get())}_{time.strftime('%Y%m%d-%H%M%S')}.log"
            with open(os.path.join(folder, name), "w", encoding="utf-8") as fh:
                fh.write(self.log.get("1.0", "end-1c"))
        except Exception:
            pass

    # ------------------------- misc -------------------------
    def set_status(self, text, color=None):
        self.status.configure(text=text)
        self.status_dot.configure(fg=color or T["dim"])
        self.status.configure(fg=color or T["dim"])

    def on_close(self):
        if self.running and self.proc and self.proc.poll() is None:
            if not messagebox.askyesno(APP_NAME, "A command is still running. Stop it and "
                                                 "quit?", icon="warning", default="no"):
                return
            try:
                self.proc.terminate()
            except Exception:
                pass
        self.save_settings()
        self.root.destroy()


# --------------------------------------------------------------------------
# Self-test: build argv for every command without opening a window
# --------------------------------------------------------------------------

def selftest():
    sample = {}
    for spec in CMDS:
        vals = {}
        for f in spec["fields"]:
            if f["kind"] == "check":
                vals[f["key"]] = False
            elif f["kind"] == "choice":
                vals[f["key"]] = f.get("default") or f["choices"][0]
            elif f["kind"] == "pairs":
                vals[f["key"]] = "0x10 0x8A\n0x11 0xFF"
            elif f["kind"] == "file_in":
                vals[f["key"]] = os.path.join(APP_DIR, "bin", "kw1281test.exe")
            elif f["kind"] == "file_out":
                vals[f["key"]] = os.path.join(APP_DIR, "dumps", f"test_{spec['id']}.bin")
            else:
                vals[f["key"]] = f.get("default") or "1"
        argv, err = build_argv(spec, vals, "COM99", "10400", "17")
        if err:
            print(f"FAIL  {spec['id']:<24} {err}")
        else:
            print(f"OK    {spec['id']:<24} {' '.join(argv)}")
        sample[spec["id"]] = vals

    # negative tests
    checks = [
        ("missing required", build_argv(CMD_BY_ID["basicsetting"], {"group": ""}, "COM1", "10400", "17")),
        ("bad number", build_argv(CMD_BY_ID["readrom"], {"address": "zzz"}, "COM1", "10400", "17")),
        ("out of range", build_argv(CMD_BY_ID["dumpvdobank"], {"bank": "9", "file": "x.bin", "start": ""}, "COM1", "10400", "17")),
        ("odd pairs", build_argv(CMD_BY_ID["writeedc15eeprom"], {"pairs": "0x10"}, "COM1", "10400", "17")),
    ]
    print()
    for name, (argv, err) in checks:
        print(f"NEG   {name:<24} -> {'REJECTED: ' + err.splitlines()[0] if err else 'ACCEPTED ' + str(argv)}")


def main():
    if "--selftest" in sys.argv:
        selftest()
        return

    if os.name == "nt":
        try:
            import ctypes
            ctypes.windll.shcore.SetProcessDpiAwareness(1)
        except Exception:
            pass

    root = tk.Tk()
    try:
        dpi = root.winfo_fpixels("1i")
        root.tk.call("tk", "scaling", dpi / 72.0)
    except Exception:
        pass
    App(root)
    root.mainloop()


if __name__ == "__main__":
    main()
