# Release notes since v1.0.12

This release includes all committed changes after `v1.0.12`.

## Highlights

- Added Marelli M73 support for two more Audi cluster variants.
- Added support for an immobilizer-equipped Audi A4 B5 VDO cluster.
- Corrected the VDO Level 7 secret used with `06 00` seeds.
- Improved VDO ROM diagnostic output and added ROM-family unlock reference data.
- Hardened EDC15 checksum verification and correction for overlapping check constraints.

## Cluster support

### Marelli M73

- Added `8D0920900M  KOMBI+WEGFAHRS. M73 D55`, used in the 2001 Audi A4 B5.
- Added `8N2920930E  KOMBI+WEGFAHRS. M73 D02`, used in the Audi TT. This variant uses the D02-specific `0xFF` unlock frame.

### Audi A4 B5 VDO

- Added support for `8D0919861H D15` clusters, which are Audi A4 B5 clusters with an immobilizer (#238).
- Immobilizer-equipped `B5-K` clusters are now distinguished from the dedicated no-immobilizer path and handled by the regular VDO cluster implementation.
- Added the `$00 $00 C $01` software-version mapping to the cluster unlock code used by the D15 variant.

## VDO diagnostics and authentication

- ROM build dates returned by custom command `$84 $02` are decoded from `DD MM YY HH MM SS` binary values and displayed as an ISO-style timestamp. Missing or invalid payloads continue to use the existing binary dump format.
- The access-level 7 secret for `06 00` seeds was corrected (#239).
- Added an internal dictionary of observed VDO ROM-family strings and their associated unlock codes. This reference data is not yet connected to the automatic unlock workflow.

## EDC15 checksum safety

- Standalone high-half checks are no longer discarded merely because another check targets the same correction word. Only exact duplicate checks are skipped; differing constraints remain visible to verification.
- Checksum correction refuses conflicting constraints unless they can be solved as a supported shared-tail pair, leaving the image unchanged.
- `WordsCorrected` now includes the spare dword written while solving a supported shared-tail pair, so the reported count matches all changed correction words.
- Added synthetic-image regression coverage for conflicting checks and shared-tail correction.

## Maintenance

- Updated the README contributor acknowledgements.
- Added the Windows publish helper script to `.gitignore`.
