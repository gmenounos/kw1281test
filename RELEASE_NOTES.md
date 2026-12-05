# Release notes since v1.0.11

This release includes all committed changes after `v1.0.11`.

## Highlights

- Replaced the EDC15 V4.1 checksum heuristics with verification and correction based on each image's own verify driver.
- Fixed EDC15 EEPROM writes that could hang the loader or write values to incorrect addresses.
- Added support for Audi TT M73 D02 clusters using part number `8N1920980`.
- Refactored the VW TP2.0 transport code for reuse and stronger frame assembly validation.

## EDC15 V4.1 flash checksums

EDC15 checksum verification now decodes the C166 verify driver embedded in each image instead of relying on fixed region tables. The new model supports the classic and late-production-driver variants, including:

- DPP stack state, active-dataset setup, and carry-over between ranges.
- Classic DPP2 page sweeps and R0 end offsets with worker overshoot.
- Every dataset in an image, since any dataset may be active.
- Late-PD RAM-crossed sweeps, image-derived accumulator bases, and 64-bit comparisons.
- Images with a standalone high-half check and images that require the standalone and code-half checks to be corrected together.

Checksum results now describe the image's actual verify-driver checks rather than estimated region matches. Flash dumps warn when a supported image fails one or more checks, while images whose driver cannot be read report the reason verification was unavailable.

Correction is deliberately conservative. It uses the four-byte correction words expected by the ECU and refuses to modify the image when:

- A checksum-worker call is not accounted for.
- A dataset is missing its header or body check.
- Different checks require conflicting bytes at the same address.
- The corrected image does not converge to valid checksums.

A refused correction leaves the input unchanged, and flashing stops before the ECU is contacted. The implementation was checked against 17 OEM images and is covered by synthetic-image unit tests through the public API.

## EDC15 EEPROM write reliability

EDC15 EEPROM writes now send one address/value pair per `0xA9`/`0xAA` loader command instead of batching multiple pairs in one command.

The loader polls the serial EEPROM after each write without reading the UART receive buffer. Sending the next pair during that interval could overrun the one-byte buffer, cause the loader to lose pairing synchronization, and leave it waiting indefinitely. Depending on how synchronization slipped, it could also write the wrong values to the wrong addresses.

One-pair commands restore an ACK-and-command round trip between writes, allowing each EEPROM operation to finish before the next pair is transmitted. The loader remains unchanged, and the pre-write EEPROM backup is retained when requested.

## Cluster support

Added Audi TT Marelli M73 D02 support for:

- `8N1920980   KOMBI+WEGFAHRS. M73 D02`

This variant uses the cluster-specific unlock frame required by the D02 firmware and is now recognized by the Marelli cluster support.

## VW TP2.0 improvements

- Introduced an `ITP20` transport interface for reusable VW TP2.0 communication.
- Moved AGD cluster communication onto the shared TP2.0 implementation.
- Added reusable CAN-backed KWP1281 interface infrastructure and supporting big-endian helpers.
- Validated incoming fragment prefixes, sequence numbers, ordering, and final-frame placement before assembling a payload.
- Added clearer SLCAN frame-matching helpers and centralized channel setup parameters.
