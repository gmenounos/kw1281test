# Release Notes

## v1.0.19

Changes since `v1.0.18` (2026-12-21).

### Highlights

- Improved NEC ROM dumping reliability and support for additional FIS controller layouts.
- Added automatic recovery from stale NEC deferred-reply state during ROM reads.
- Reduced Audi C5 memory-read timeouts and increased EEPROM write blocks to 18 bytes.
- Added detailed progress reporting for upper-bank NEC ROM dumps.
- Bumped the assembly, file, and package versions to `1.0.19`.

### NEC ROM dumping

- Added support for both VWK501-lineage and `3B0920849C` FIS display-task frame signatures when locating and restoring the upper-bank dump hijack point.
- Detects 48 KB µPD784035 MFA controllers, which do not have an upper 64 KB ROM bank, and directs users to the supported `DumpVdoNecRom` command instead.
- Clears stale deferred NEC replies and retries failed ROM reads for both standard NEC ROM dumps and upper-bank dumps.
- Reports the completed upper-bank address, percentage, bytes written, transfer rate, elapsed time, and estimated remaining time for every dump chunk.
- Identifies the matched FIS layout when the frame signature is discovered and uses that signature when safely restoring the stack slot.

### Cluster reliability and coverage

- Added a 20 ms delay between Audi C5 `ReadMemory` requests, allowing inter-processor FIS traffic to proceed and reducing primary- and secondary-processor timeouts.
- Increased Audi C5 EEPROM writes from 8-byte to 18-byte blocks.
- Added Marelli M73 part number `8L0920900F  KOMBI+WEGFAHRS. M73 D55` for Audi A3 clusters.

### Included commits

- `f7efeb4` - Delay Audi C5 memory reads and increase EEPROM write block size
- `6270360` - Improve NEC ROM dumping reliability
