# Release notes since v1.0.9

> Draft: includes committed changes after `v1.0.9` and the current uncommitted work. The project version is now `1.0.11`.

## Highlights

- Added EEPROM dumping for supported Magneti Marelli AGD instrument clusters over the CAN bus.
- Added unlock data for the VDO cluster firmware `KB5M07HH 08.10`.
- Expanded known Magneti Marelli M73 cluster coverage for additional Beetle and Audi TT variants.
- Added .NET 10 builds alongside the existing .NET 11 builds.

## Magneti Marelli AGD support

The new `DumpMarelliAgdEeprom` command supports AGD clusters such as `6L0920823` and `6Q0920804` by communicating with a serial SLCAN adapter, including CANable-compatible devices.

```text
KW1281Test PORT BAUD ADDRESS DumpMarelliAgdEeprom FILENAME [--verbose]
```

The command:

- Establishes a VW TP2.0 channel over CAN and performs security access.
- Reads the 2 KB cluster EEPROM using KWP2000 memory reads.
- Writes the dump to the specified file and prints the detected SKC.
- Requires the SLCAN adapter to be connected directly to the cluster CAN wires. The `BAUD` and `ADDRESS` arguments are retained for CLI compatibility but are not used for the CAN operation.

AGD clusters detected during an ordinary SKC lookup now direct users to the new command instead of reporting the cluster as unsupported.

## Cluster support

- Added VDO unlock code and stack-smash data for `KB5M07HH 08.10` (`3U0920842B V04`).
- Corrected unlock-code matching for `VCLM09MH 09.00` (`3BD920848E V03`).
- Added known M73 EEPROM layouts for:
  - Beetle `1C0919861AX` (`M73 V26`) (#18).
  - Audi TT `8N1919880E` (`M73 D29`) (#18).
  - Audi TT `8N1920930Q` (`M73 D14`) (#223).
- Refactored Marelli EEPROM and flash upload configuration so loader entry points, register blocks, and memory ranges are selected consistently.
- Corrected the loader entry-point selection used by Marelli flash dumps, including first-generation Audi TT clusters.

## Platform and packaging

- The application and test project now target both .NET 10 and .NET 11.
- Publishing scripts now produce the normal .NET 11 Windows, macOS, Linux x64, and Linux ARM64 builds, plus limited-time .NET 10 Windows and macOS builds.
- Windows and macOS publishing scripts were replaced with clearer, failure-checking versions.
- README build and run instructions now document selecting either `net10.0` or `net11.0`.

## Internal improvements

- Added reusable SLCAN frame handling and VW TP2.0/KWP2000 response assembly.
- Added batched raw serial writes for generic serial ports.
- Added big-endian integer conversion for the AGD security-access response.
