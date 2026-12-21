# Release Notes

## v1.0.18

Changes since `v1.0.17` (2026-12-21).

### Highlights

- Added cluster-aware EEPROM writing and reset support through the shared cluster interface.
- Improved Audi, Marelli M73, and Bosch RB4/RB8 cluster selection and protocol handling.
- Expanded SLCAN firmware detection for additional CANable-compatible adapters.
- Bumped the assembly, file, and package versions to `1.0.18`.

### Cluster operations

- `WriteEeprom` and `LoadEeprom` now route cluster requests through cluster-specific implementations, allowing each supported family to apply its required unlock and write behavior.
- VDO clusters now support EEPROM writes through the cluster interface with writes of up to 16 bytes per block.
- Audi A4 B5 clusters without an immobilizer retain their 8-byte EEPROM writes and gain a custom reset sequence.
- Audi C5 reset operations now perform the required special-protocol unlock before sending the reset command.
- Bosch RB4/RB8 clusters now support reset through KWP2000 after switching to a diagnostic session.
- Unsupported EEPROM write or reset operations are reported explicitly instead of being sent through an assumed VDO implementation.

### Cluster detection

- Marelli M73 identification is checked before Audi C5 families, preventing M73 clusters with overlapping part-number prefixes from being treated as Audi C5 clusters.
- Audi C5-family detection now includes `8L0920` while excluding M73 clusters.
- RB4 and RB8 instrument clusters are detected automatically; KWP1281 is ended before establishing the required KWP2000 connection.
- The Audi SKC workflow now uses `Audi.bin` as its intermediate EEPROM dump filename.

### SLCAN compatibility

- Firmware probing now recognizes classic `Vxxxx` responses plus `canable-fw`, CANable 2 firmware URL strings, and `+Board:` version banners.
- Adapter initialization no longer sends the optional `Z1` command, improving compatibility with firmware that does not implement it.

### Command documentation

- Corrected the command help and README entry for `WriteEepromAudiC5 ADDRESS FILENAME` and its 2048-byte address-plus-size limit.

### Included commit

- `edcce53` - Add cluster EEPROM and reset support (closes #245, #247, and #248)
