# Release notes since v1.0.13

No commits have been added after `v1.0.13`. These notes also include the current uncommitted changes, which prepare version `1.0.14`.

## Highlights

- Expanded support for Audi C5-family clusters across EEPROM access, memory dumps, and reset commands.
- Added Audi C5 memory dumping through the special Audi diagnostic protocol.
- Added EEPROM write range protection and automatic cluster reset after a write.
- Improved Audi C5 authentication and protocol diagnostics.
- Bumped the application version to `1.0.14`.

## Audi C5 cluster support

- Centralized recognition of Audi C5-family instrument clusters with `4B0920`, `4Z7920`, `8D0920`, or `8Z0920` part-number prefixes.
- EEPROM dumps now automatically select the Audi C5 implementation for recognized clusters.
- Cluster reset now authenticates to the Audi C5 special protocol and sends the C5 reset command instead of using the VDO reset path.
- The Audi C5 EEPROM-write command now establishes and closes its own diagnostic session before returning.

## Audi C5 memory and EEPROM operations

- Added `DumpMem` support for Audi C5 clusters using 24-bit addresses and 16-byte read chunks.
- Added protocol-level memory reads with validation of the response type and length. Unexpected replies are logged and represented by zero-filled bytes so the requested dump remains complete.
- Audi C5 authentication now permits the expected preliminary unlock NAK and proceeds with the supported password login flow.
- EEPROM file writes are rejected when the starting address plus file size would exceed the 2048-byte EEPROM.
- Audi C5 clusters are reset automatically after EEPROM data is written, removing the need to power-cycle them manually for the new data to take effect.

## Diagnostics and maintenance

- Added clearer logging for custom password attempts, login success, protocol transitions, access-level requests, reset requests, and transmitted blocks.
- Unified Audi C5 detection across SKC retrieval, EEPROM operations, memory dumps, and reset handling.
- Updated assembly, file, and package versions from `1.0.13` to `1.0.14`.
