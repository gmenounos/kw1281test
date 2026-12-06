# KW1281 GUI

A desktop front-end for [`kw1281test`](../README.md), the KW1281 / KWP2000 tool for
VW-Audi-Škoda-SEAT cars of roughly 1996-2005.

The command-line tool has 50-odd commands with positional arguments in a fixed order, hex
addresses, and optional flags. This wrapper gives you a port picker, a controller picker, one
form per command, a live log, and a copyable command line for every run — so you can see exactly
what is being sent over the cable.

- **No dependencies.** Python 3.8+ and the standard library (`tkinter`) only.
- **Nothing hidden.** Every run prints the equivalent `kw1281test ...` invocation first.
- **Windows, macOS, Linux** — the GUI is plain tkinter; the tool underneath is the platform
  binary you point it at.

![the GUI](docs/screenshot.png)

## Quick start

1. Get `kw1281test`:
   - press **Get latest build** in the app (it downloads the Windows release into `bin/`), or
   - build from source at the repo root (`dotnet build`) — the GUI finds `bin/Debug/net10.0/`, or
   - press **Choose exe** and point it at any existing binary.
2. Plug in the KKL / FTDI cable. Press ⟳ next to **Port** if it does not appear.
3. Set **Baud** (10400 for clusters, 9600 for engine / airbag / CCM / radio) and **Address**
   (`01` engine, `17` cluster, `46` comfort module, `56` radio — typed in **hex**, as the tool
   requires).
4. Pick a command, fill in the parameters, press **Run** (or `Ctrl+Enter`).

Run it with `launch.bat` on Windows, or `python3 kw1281_gui.py` anywhere.

## What it covers

| Group | Commands |
|---|---|
| Diagnostics | `ReadIdent`, `ReadFaultCodes`, `ClearFaultCodes`, `AutoScan`, `ReadSoftwareVersion`, `Reset`, `ActuatorTest`, `BasicSetting`, `GroupRead`, `MapEeprom`, `GetClusterId` |
| Adaptation & coding | `AdaptationRead`, `AdaptationTest`, `AdaptationSave`, `SetSoftwareCoding`, `FindLogins`, `GetSKC`, `ToggleRB4Mode` |
| Memory reads | `DumpEeprom` (range and whole-chip), `DumpMem`, `DumpRam`, `DumpRom`, `DumpRBxMem`, `DumpRBxMemOdd`, `DumpMarelliMem`, `DumpCcmRom`, `ReadEeprom`, `ReadRAM`, `ReadROM` |
| Platform dumps | `DumpEdc15Eeprom`, `DumpS12H256`, `DumpS12H256Eeprom`, `DumpS12H256Ram`, `DumpVdoBank`, `DumpVdoNecRom`, `DumpVdoNecRomHigh`, `DumpMarelliFlash`, `DumpMarelliAgdEeprom` |
| Flash | `DumpEdc15Flash`, `DumpEdc15FlashBoot`, `DumpEdc16Flash`, `LoadEdc15Flash`, `LoadEdc15FlashBoot`, `LoadEdc16Flash`, `LoadEdc15Eeprom` |
| Writes | `WriteEeprom`, `WriteEdc15Eeprom`, `WriteRAM`, `WriteEepromAudiC5`, `LoadEeprom` |
| Radio | `ClarionVWPremium4SafeCode`, `DelcoVWPremium5SafeCode` |

Parameter fields validate as you type: numbers accept `1234` or `0x4D2`, ranges are enforced
(channel 0-99, bank 1-7, EEPROM address 0-0x1FF ...), input images must exist, and
`WriteEdc15Eeprom` takes one `address value` pair per line.

## Behaviour worth knowing

- **Dump filenames are generated for you.** Leave a filename blank and the app writes
  `<Command>_<Address>_<timestamp>.bin` into the output folder. Every run is appended to
  `logs/` if *Auto-save log* is ticked.
- **`ActuatorTest` pauses between actuators.** With piped stdin the tool prints
  `WAITING_FOR_INPUT` and reads `N` / `Q`; the app watches for that marker and shows
  **Next actuator** / **Quit** buttons instead of appearing to hang.
- **`LoadEdc16Flash` runs in its own console window** when it may ask `[y/N]` about checksum
  mismatches, because `Console.ReadKey` cannot read from a redirected pipe.
- **Writes ask first.** Every `Load*` / `Write*` command, and every bench-only procedure,
  shows a confirmation dialog naming what is about to be modified.
- **Ports come from two sources.** The dropdown is filled from the registry (or `/dev/ttyUSB*`),
  and is corrected from the tool's own `Available ports:` line after a failed run.
- **Slow first launch is normal.** The self-contained release is a 13.7 MB single-file .NET
  bundle; Windows Defender scans it on launch. The app shows a "still starting" note after
  6 seconds rather than looking frozen.

## Safety

Dumps are read-only. Writes are not: a dropped byte during an adaptation save or a flash write
leaves a module half-coded, and the K-line is shared and single-master, so nothing else may poll
the bus at the same time. Put the car on a charger for write sessions, dump before you write, and
never rewrite an odometer — it is fraud in every jurisdiction and the RB4-family EEPROM has
checksum-protected regions that brick the cluster when patched blind.

## Tests

```sh
python3 kw1281_gui.py --selftest      # builds argv for all commands, plus negative cases
python3 tests/verify_argv.py          # runs every argv against the real binary (COM99)
python3 tests/audit_layout.py         # clipped / zero-size widget check
python3 tests/shot.py [default|params|run]   # screenshots for docs
```

`verify_argv.py` relies on the tool validating arguments before it opens the port: an accepted
command line reaches `Unable to open port COM99`, a rejected one dumps the usage text.

## Licence

MIT, same as `kw1281test`.
