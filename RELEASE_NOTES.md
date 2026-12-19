# Release Notes

## v1.0.17

Changes since `v1.0.16` (2026-12-19).

### Highlights

- Added Audi C5 secondary-processor memory reads using alternate diagnostic block framing.
- Increased Audi C5 memory and EEPROM dump read sizes from 16 and 8 bytes to 21 and 20 bytes, respectively.
- Expanded EEPROM dump handling to all cluster identifiers containing `4D0919` while retaining that cluster family's 8-byte read limit.
- Bumped the assembly, file, and package versions to `1.0.17`.

### Audi C5 memory access

- Addresses with the high bit set in the segment byte now select the secondary processor and use the alternate `0xD2` start-of-block marker; normal primary-processor reads continue to use `0xD1`.
- Block read and write helpers now accept the expected start marker, validate it on incoming responses, and report the expected and received marker when validation fails.

### EEPROM compatibility

- Audi C5 EEPROM dumps now use reads of up to 20 bytes per block.
- Cluster identification recognizes the broader `4D0919` prefix, including part numbers beyond the previously supported `4D0919035P`, and uses the VDO EEPROM implementation with an 8-byte maximum read.

### Included commit

- `d9e66f5` - Support secondary processor memory reads
