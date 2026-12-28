using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace BitFab.KW1281Test.Cluster;

partial class MarelliCluster : ICluster
{
    private const ushort SmallEepromEntryPoint = 0x0200;
    private const ushort SmallEepromRegisterBlock = 0x0800;
    private const ushort SmallEepromAddress = 0x0C00; // 3072
    private const ushort SmallEepromSize = 0x0400; // 1024

    private const ushort LargeEepromEntryPoint = 0x0400;
    private const ushort LargeEepromRegisterBlock = 0x2000;
    private const ushort LargeEepromAddress = 0x3800; // 14336
    private const ushort LargeEepromSize = 0x0800; // 2048

    public void UnlockForEepromReadWrite()
    {
        // Nothing to do
    }

    public string DumpEeprom(
        uint? address, uint? length, string? dumpFileName, byte? _)
    {
        address ??= GetDefaultAddress();
        if (length is null)
        {
            if (address == SmallEepromAddress)
            {
                length = SmallEepromSize;
            }
            else
            {
                length = LargeEepromSize;
            }
        }

        dumpFileName ??= $"marelli_mem_0x{address:X4}.bin";

        var bytes = DumpMem(dumpFileName, (ushort)address, (ushort)length);
        if (bytes.Length == 0)
        {
            File.Delete(dumpFileName);
        }

        return dumpFileName;
    }

    /// <summary>
    /// Dumps the cluster's flash. On the 128 KB DG128A parts this walks all eight 16 KB
    /// pages through the PPAGE window; on the 64 KB parts it reads the flat $1000-$FFFF
    /// range. The low 4 KB of the 64 KB parts is RAM/registers/EEPROM, not flash.
    /// </summary>
    public string DumpFlash(string? dumpFileName, int? dumpBaud = null)
    {
        int hostBaud = dumpBaud ?? 9600;
        byte divisor = BaudToDivisor(hostBaud, 8_000_000);
        Log.WriteLine($"Dump baud: {hostBaud} (divisor ${divisor:X2}, actual {BaudFromDivisor(divisor, 8_000_000)}).");
        if (hostBaud > 9600)
        {
            Log.WriteLine("The raw dump has no checksum; verify the result (CRC-32) after a fast dump.");
        }

        if (HasSmallEeprom())
        {
            dumpFileName ??= "marelli_flash_64k.bin";
            Log.WriteLine("Known cluster. Appears to have the small EEPROM.");
            Log.WriteLine("64 KB flat flash: dumping $1000-$FFFF (60 KB).");
            Log.WriteLine("The low 4 KB ($0000-$0FFF) is RAM, registers and EEPROM, not flash.");
            return DumpFlatFlash(dumpFileName, divisor, hostBaud);
        }

        if (HasLargeEeprom() || VinRegex.IsMatch(_ecuInfo))
        {
            dumpFileName ??= "marelli_flash_128k.bin";
            Log.WriteLine(HasLargeEeprom()
                ? "Known cluster. Appears to have the large EEPROM."
                : "Unknown cluster. Appears to have the large EEPROM.");
            Log.WriteLine("128 KB paged flash: dumping 8 x 16 KB pages through the PPAGE window.");
            return DumpBankedFlash(
                dumpFileName,
                LargeEepromEntryPoint >> 8,
                divisor,
                hostBaud);
        }

        if (_ecuInfo.Contains("Ident.-Nr. Wegfahrs.:"))
        {
            dumpFileName ??= "marelli_flash_64k.bin";
            Log.WriteLine("Unknown cluster. Appears to have the small EEPROM.");
            Log.WriteLine("64 KB flat flash: dumping $1000-$FFFF (60 KB).");
            Log.WriteLine("The low 4 KB ($0000-$0FFF) is RAM, registers and EEPROM, not flash.");
            return DumpFlatFlash(dumpFileName, divisor, hostBaud);
        }

        Log.WriteLine();
        Log.WriteLine("Unsupported Marelli cluster version.");
        Log.WriteLine("Flash dump is only supported for known small/large EEPROM clusters.");
        throw new UnableToProceedException();
    }

    private static readonly Regex VinRegex = VINRegex();

    private ushort GetDefaultAddress()
    {
        if (HasSmallEeprom())
        {
            Log.WriteLine("Known cluster. Appears to have the small EEPROM.");
            return SmallEepromAddress;
        }
        else if (HasLargeEeprom())
        {
            Log.WriteLine("Known cluster. Appears to have the large EEPROM.");
            return LargeEepromAddress;
        }
        else if (VinRegex.IsMatch(_ecuInfo))
        {
            Log.WriteLine("Unknown cluster. Appears to have the large EEPROM.");
            return LargeEepromAddress;
        }
        else if (_ecuInfo.Contains("Ident.-Nr. Wegfahrs.:"))
        {
            Log.WriteLine("Unknown cluster. Appears to have the small EEPROM.");
            return SmallEepromAddress;
        }
        else
        {
            Log.WriteLine();
            Log.WriteLine("Unsupported Marelli cluster version.");
            Log.WriteLine("You can try the following commands to see if either produces a dump file.");
            Log.WriteLine("Then please contact the program author with the results.");
            Log.WriteLine();

            var prefix = string.Join(' ', Program.CommandAndArgs.Take(4));
            Log.WriteLine($"{prefix} DumpMarelliMem {SmallEepromAddress} {SmallEepromSize}");
            Log.WriteLine($"{prefix} DumpMarelliMem {LargeEepromAddress} {LargeEepromSize}");

            throw new UnableToProceedException();
        }
    }

    /// <summary>
    /// Dumps memory from a Marelli cluster to a file.
    /// </summary>
    private byte[] DumpMem(
        string filename,
        ushort address,
        ushort count)
    {
        byte entryH; // High byte of code entry point
        byte regBlockH; // High byte of register block

        if (HasSmallEeprom())
        {
            entryH = SmallEepromEntryPoint >> 8;
            regBlockH = SmallEepromRegisterBlock >> 8;
        }
        else if (HasLargeEeprom())
        {
            entryH = LargeEepromEntryPoint >> 8;
            regBlockH = LargeEepromRegisterBlock >> 8;
        }
        else if (address == SmallEepromAddress && count == SmallEepromSize)
        {
            Log.WriteLine("Untested cluster version! You may need to disconnect your battery if this fails.");

            entryH = SmallEepromEntryPoint >> 8;
            regBlockH = SmallEepromRegisterBlock >> 8;
        }
        else if (address == LargeEepromAddress && count == LargeEepromSize)
        {
            Log.WriteLine("Untested cluster version! You may need to disconnect your battery if this fails.");

            entryH = LargeEepromEntryPoint >> 8;
            regBlockH = LargeEepromRegisterBlock >> 8;
        }
        else
        {
            Log.WriteLine("Unsupported cluster software version");
            return [];
        }

        Log.WriteLine($"entryH: 0x{entryH:X2}, regBlockH: 0x{regBlockH:X2}, count: 0x{count:X4}");

        if (!EnterLoader(entryH))
        {
            return [];
        }

        // Now we write a small memory dump program to the 68HC12 processor

        Log.WriteLine("Writing memory dump program to cluster microcontroller");
        Log.WriteLine($"(Entry: ${entryH:X2}00, RegBlock: ${regBlockH:X2}00, Start: ${address:X4}, Count: ${count:X4})");

        var program = BuildFlatDumpProgram(entryH, regBlockH, address, count, 0x34);
        if (!WriteMarelliBlockAndReadAck(program))
        {
            return [];
        }

        Log.WriteLine("Receiving memory dump");

        var mem = ReadDumpBytes(count);

        File.WriteAllBytes(filename, mem);
        Log.WriteLine($"Saved memory dump to {filename}");

        Log.WriteLine("Done");

        _kwp1281.SetDisconnected(); // Don't try to send EndCommunication block

        return mem;
    }

    /// <summary>
    /// Enters the 0x6C RAM loader and sends the header block, retrying with the unlock
    /// frame if the loader does not acknowledge the header.
    /// </summary>
    private bool EnterLoader(byte entryH, byte baudDivisor = 0x34, int hostBaud = 9600)
    {
        Log.WriteLine("Sending block 0x6C");
        _kwp1281.SendBlock([0x6C]);

        Thread.Sleep(200);
        _kwp1281.KwpCommon.Interface.ClearReceiveBuffer();   // optional, defensive

        var oldReadTimeout = _kwp1281.KwpCommon.Interface.ReadTimeout;
        _kwp1281.KwpCommon.Interface.ReadTimeout = 500;
        try
        {
            // Note that the loader header block should not contain any 0x0A bytes or the first
            // one will be interpreted as the beginning of an unlock frame by certain clusters.
            if (!WriteLoaderHeaderBlock(entryH, baudDivisor))
            {
                return false;
            }
        }
        catch (TimeoutException)
        {
            Log.WriteLine("Timed out. Cluster may need an unlock frame.");
            SendUnlockFrame();

            // Now try sending the header block again
            if (!WriteLoaderHeaderBlock(entryH, baudDivisor))
            {
                return false;
            }
        }
        finally
        {
            _kwp1281.KwpCommon.Interface.ReadTimeout = oldReadTimeout;
        }

        // The loader sent the header ACK at the old baud and has now programmed SC1BDL
        // from the header. Switch the tester to match before the load block.
        if (hostBaud != 9600)
        {
            Log.WriteLine($"Switching to {hostBaud} baud for the dump.");
            _kwp1281.KwpCommon.Interface.SetBaudRate(hostBaud);
        }

        return true;
    }

    private byte[] ReadDumpBytes(int count)
    {
        var kwpCommon = _kwp1281.KwpCommon;
        var mem = new byte[count];
        for (int i = 0; i < count; i++)
        {
            mem[i] = kwpCommon.ReadByte();
        }

        return mem;
    }

    /// <summary>
    /// Builds the small RAM program that dumps a flat 16-bit address range.
    /// The first two bytes of the returned array are the load address; the loader
    /// consumes them and writes the rest of the program to that address.
    /// </summary>
    private static byte[] BuildFlatDumpProgram(
        byte entryH, byte regBlockH, ushort address, ushort count, byte baudDivisor)
    {
        var startH = (byte)(address / 256);
        var startL = (byte)(address % 256);

        var end = address + count;
        var endH = (byte)(end / 256);
        var endL = (byte)(end % 256);

        return
        [
            entryH, 0x00, // Address $xx00

            0x14, 0x50,                     // orcc #$50
            0x07, 0x32,                     // bsr FeedWatchdog

            // Set baud rate to 9600
            0xC7,                           // clrb
            0x7B, regBlockH, 0xC8,          // stab SC1BDH
            0xC6, baudDivisor,              // ldab #<dump divisor>
            0x7B, regBlockH, 0xC9,          // stab SC1BDL

            // Enable transmit, disable UART interrupts
            0xC6, 0x08,                     // ldab #$08
            0x7B, regBlockH, 0xCB,          // stab SC1CR2

            0xCE, startH, startL,           // ldx #start
            // SendLoop:
            0xA6, 0x30,                     // ldaa 1,X+
            0x07, 0x0F,                     // bsr SendByte
            0x8E, endH, endL,               // cpx #end
            0x26, 0xF7,                     // bne SendLoop
            // Poison the watchdog to force a reboot
            0xCC, 0x11, 0x11,               // ldd #$1111
            0x7B, regBlockH, 0x17,          // stab COPRST
            0x7A, regBlockH, 0x17,          // staa COPRST
            0x3D,                           // rts

            // SendByte:
            0xF6, regBlockH, 0xCC,          // ldab SC1SR1
            0x7A, regBlockH, 0xCF,          // staa SC1DRL
            // TxBusy:
            0x07, 0x06,                     // bsr FeedWatchdog
            // Loop until TC (Transmit Complete) bit is set
            0x1F, regBlockH, 0xCC, 0x40, 0xF9,   // brclr SC1SR1,$40,TxBusy
            0x3D,                           // rts

            // FeedWatchdog:
            0xCC, 0x55, 0xAA,               // ldd #$55AA
            0x7A, regBlockH, 0x17,          // staa COPRST
            0x7B, regBlockH, 0x17,          // stab COPRST
            0x3D,                           // rts
        ];
    }

    /// <summary>
    /// Dumps 128 KB of paged flash by setting PPAGE for each 16 KB page and reading the
    /// $8000-$BFFF window. Also reads the fixed page 6/7 mappings so the host can verify
    /// that the bank switch worked.
    /// </summary>
    private string DumpBankedFlash(
        string filename, byte entryH, byte baudDivisor, int hostBaud)
    {
        const byte regBlockH = LargeEepromRegisterBlock >> 8; // DG128A: registers at $2000
        const byte ppageOffset = 0xFF;  // DG128A PPAGE is at register base + $FF
        const int pageSize = 0x4000;    // 16 KB
        const int pageCount = 8;        // 128 KB
        const int flashSize = pageSize * pageCount;
        const int transferSize = flashSize + (2 * pageSize); // + fixed page 6/7 self-check

        if (!EnterLoader(entryH, baudDivisor, hostBaud))
        {
            return string.Empty;
        }

        Log.WriteLine("Writing flash dump program to cluster microcontroller");
        Log.WriteLine($"(Entry: ${entryH:X2}00, RegBlock: ${regBlockH:X2}00, Pages: 0-{pageCount - 1}, PPAGE: ${regBlockH:X2}{ppageOffset:X2})");

        var program = BuildBankedFlashProgram(entryH, regBlockH, baudDivisor);
        if (!WriteMarelliBlockAndReadAck(program))
        {
            return string.Empty;
        }

        Log.WriteLine($"Receiving {transferSize} bytes ({flashSize / 1024} KB flash + {2 * pageSize / 1024} KB self-check)");
        var mem = ReadDumpBytes(transferSize);

        // Pages 6 and 7 are also fixed at $4000-$7FFF and $C000-$FFFF. The program reads
        // them a second time through the fixed mapping, so matching copies prove that the
        // PPAGE switch actually selected the requested page.
        bool page6Matches = mem.AsSpan(6 * pageSize, pageSize)
            .SequenceEqual(mem.AsSpan(flashSize, pageSize));
        bool page7Matches = mem.AsSpan(7 * pageSize, pageSize)
            .SequenceEqual(mem.AsSpan(flashSize + pageSize, pageSize));

        if (page6Matches && page7Matches)
        {
            Log.WriteLine("Self-check passed: PPAGE pages 6/7 match the fixed pages.");
        }
        else
        {
            if (!page6Matches)
            {
                Log.WriteLine("WARNING: page 6 read via PPAGE does not match fixed page 6 at $4000-$7FFF.");
                Log.WriteLine("(MISC.ROMHM can disable the fixed $4000-$7FFF mapping; verify page 7 instead.)");
            }

            if (!page7Matches)
            {
                Log.WriteLine("WARNING: page 7 read via PPAGE does not match fixed page 7 at $C000-$FFFF.");
            }
        }

        File.WriteAllBytes(filename, mem[..flashSize]);
        Log.WriteLine($"Saved flash dump to {filename}");

        Log.WriteLine("Done");

        _kwp1281.SetDisconnected(); // Don't try to send EndCommunication block

        return filename;
    }

    /// <summary>
    /// Writes a full 2048-byte EEPROM image to a 128 KB (DG128A) cluster via K-line
    /// RAM loader with checksum verification and full readback verification.
    /// </summary>
    public void WriteEepromFile(string filename)
    {
        if (!(HasLargeEeprom() || VinRegex.IsMatch(_ecuInfo)))
        {
            Log.WriteLine("WriteMarelliEeprom is only supported on 128 KB (large EEPROM / DG128A) clusters.");
            throw new UnableToProceedException();
        }

        if (!File.Exists(filename))
        {
            Log.WriteLine($"File not found: {filename}");
            throw new UnableToProceedException();
        }

        byte[] image = File.ReadAllBytes(filename);
        WriteEepromImage(image, filename);
    }

    private void WriteEepromImage(byte[] image, string? sourceLabel = null)
    {
        if (!(HasLargeEeprom() || VinRegex.IsMatch(_ecuInfo)))
        {
            Log.WriteLine("WriteMarelliEeprom is only supported on 128 KB (large EEPROM / DG128A) clusters.");
            throw new UnableToProceedException();
        }

        if (image.Length != LargeEepromSize)
        {
            Log.WriteLine($"Invalid EEPROM image size: {image.Length} bytes (expected {LargeEepromSize} bytes).");
            throw new UnableToProceedException();
        }

        const byte entryH = LargeEepromEntryPoint >> 8;       // $04 -> $0400
        const byte regBlockH = LargeEepromRegisterBlock >> 8; // $20 -> $2000

        if (!EnterLoader(entryH, 0x34, 9600))
        {
            return;
        }

        string sourceInfo = sourceLabel is not null ? $" (source: {sourceLabel})" : string.Empty;
        Log.WriteLine($"Writing EEPROM flasher stub to cluster microcontroller{sourceInfo}");
        var program = BuildWriteEepromProgram(entryH, regBlockH);
        if (!WriteMarelliBlockAndReadAck(program))
        {
            return;
        }

        Thread.Sleep(50);

        Log.WriteLine($"Sending {image.Length} bytes to cluster RAM ($0600-$0DFF)...");
        ushort sum = 0;
        var kwpCommon = _kwp1281.KwpCommon;
        foreach (byte b in image)
        {
            kwpCommon.WriteByte(b);
            sum += b;
        }
        kwpCommon.WriteByte((byte)(sum >> 8));
        kwpCommon.WriteByte((byte)(sum & 0xFF));
        Log.WriteLine($"Sent payload checksum: 0x{sum:X4}");

        var oldTimeout = kwpCommon.Interface.ReadTimeout;
        kwpCommon.Interface.ReadTimeout = 10000;
        byte[] readback;
        try
        {
            byte status = kwpCommon.ReadByte();
            if (status != 0xAA)
            {
                Log.WriteLine($"Cluster rejected EEPROM payload with status 0x{status:X2} (expected 0xAA). EEPROM was NOT modified.");
                _kwp1281.SetDisconnected();
                return;
            }

            Log.WriteLine("Checksum OK (0xAA). Writing changed EEPROM bytes...");
            for (int i = 0; i < 32; i++)
            {
                byte p = kwpCommon.ReadByte();
                Log.Write(p == 0x2E ? "." : "?");
            }
            Log.WriteLine();

            Log.WriteLine($"Receiving {LargeEepromSize}-byte readback verification...");
            readback = ReadDumpBytes(LargeEepromSize);
        }
        catch (TimeoutException)
        {
            Log.WriteLine("Timed out waiting for EEPROM write/readback response.");
            _kwp1281.SetDisconnected();
            return;
        }
        finally
        {
            kwpCommon.Interface.ReadTimeout = oldTimeout;
        }

        _kwp1281.SetDisconnected();

        if (readback.SequenceEqual(image))
        {
            Log.WriteLine($"EEPROM write verified OK ({LargeEepromSize}/{LargeEepromSize} bytes match).");
        }
        else
        {
            int firstDiff = -1;
            int diffCount = 0;
            for (int i = 0; i < LargeEepromSize; i++)
            {
                if (readback[i] != image[i])
                {
                    if (firstDiff < 0) firstDiff = i;
                    diffCount++;
                }
            }

            const string failFile = "marelli_eeprom_verify_failed.bin";
            File.WriteAllBytes(failFile, readback);
            Log.WriteLine($"EEPROM VERIFY FAILED: {diffCount} differing byte(s). First diff at 0x{firstDiff:X4} (expected 0x{image[firstDiff]:X2}, got 0x{readback[firstDiff]:X2}).");
            Log.WriteLine($"Saved readback dump to {failFile}");
        }
    }

    private static byte[] BuildWriteEepromProgram(byte entryH, byte regBlockH)
    {
        var code = new List<byte> { entryH, 0x00 };
        var labels = new Dictionary<string, int>();
        var rel8Fixes = new List<(int pos, string target)>();
        var rel16Fixes = new List<(int pos, string target)>();
        var jsrFixes = new List<(int pos, string target)>();

        void Label(string name) => labels[name] = code.Count;
        void EmitJsr(string target)
        {
            code.Add(0x16);
            jsrFixes.Add((code.Count, target));
            code.AddRange([0x00, 0x00]);
        }
        void EmitRel8(byte opcode, string target)
        {
            code.Add(opcode);
            rel8Fixes.Add((code.Count, target));
            code.Add(0x00);
        }
        void EmitRel16(byte op1, byte op2, string target)
        {
            code.AddRange([op1, op2]);
            rel16Fixes.Add((code.Count, target));
            code.AddRange([0x00, 0x00]);
        }

        code.AddRange([0x14, 0x50]); // orcc #$50
        EmitJsr("FeedWatchdog");

        // Configure SCI0 for 9600 baud
        code.AddRange([0xC7, 0x7B, regBlockH, 0xC8]);       // clrb ; stab SC1BDH
        code.AddRange([0xC6, 0x34, 0x7B, regBlockH, 0xC9]); // ldab #$34 ; stab SC1BDL

        // Clear RX flags and enable RX only (RE=1, TE=0)
        code.AddRange([0xF6, regBlockH, 0xCC]);             // ldab SC1SR1
        code.AddRange([0xF6, regBlockH, 0xCF]);             // ldab SC1DRL
        code.AddRange([0xC6, 0x04, 0x7B, regBlockH, 0xCB]); // ldab #$04 ; stab SC1CR2

        // sum ($05F0) = 0, X = $0600
        code.AddRange([0xCC, 0x00, 0x00, 0x7C, 0x05, 0xF0]); // ldd #$0000 ; std $05F0
        code.AddRange([0xCE, 0x06, 0x00]);                   // ldx #$0600

        Label("RecvLoop");
        EmitJsr("RecvByte");
        code.AddRange([0x6A, 0x30]);             // staa 1,X+
        code.AddRange([0xB7, 0x01, 0x87]);       // tfr a,b ; clra
        code.AddRange([0xF3, 0x05, 0xF0]);       // addd $05F0
        code.AddRange([0x7C, 0x05, 0xF0]);       // std $05F0
        code.AddRange([0x8E, 0x0E, 0x00]);       // cpx #$0E00
        EmitRel8(0x26, "RecvLoop");              // bne RecvLoop

        // Receive expected 16-bit BE checksum into $05F2-$05F3
        EmitJsr("RecvByte");
        code.AddRange([0x7A, 0x05, 0xF2]);       // staa $05F2
        EmitJsr("RecvByte");
        code.AddRange([0x7A, 0x05, 0xF3]);       // staa $05F3

        // Switch SCI0 to TX only (TE=1, RE=0)
        code.AddRange([0xC6, 0x08, 0x7B, regBlockH, 0xCB]); // ldab #$08 ; stab SC1CR2

        // Compare checksum
        code.AddRange([0xFC, 0x05, 0xF0]);       // ldd $05F0
        code.AddRange([0xB3, 0x05, 0xF2]);       // cpd $05F2
        EmitRel8(0x27, "SumOk");                 // beq SumOk

        // Checksum mismatch: send 0xEE and reboot without touching EEPROM
        code.AddRange([0x86, 0xEE]);             // ldaa #$EE
        EmitJsr("SendByte");
        code.AddRange([0xCC, 0x11, 0x11, 0x7B, regBlockH, 0x17, 0x7A, regBlockH, 0x17, 0x3D]);

        Label("SumOk");
        code.AddRange([0x86, 0xAA]);             // ldaa #$AA
        EmitJsr("SendByte");

        // Unlock EEPROM protection (EEPROT = $00)
        code.AddRange([0x87, 0x7A, regBlockH, 0xF1]); // clra ; staa EEPROT

        code.AddRange([0xCE, 0x06, 0x00]);       // ldx #$0600 (source RAM)
        code.AddRange([0xCD, 0x38, 0x00]);       // ldy #$3800 (target EEPROM)

        Label("WriteLoop");
        code.AddRange([0xA6, 0x00]);             // ldaa 0,X
        code.AddRange([0xA1, 0x40]);             // cmpa 0,Y
        EmitRel8(0x27, "NextByte");              // beq NextByte (already matches)

        code.AddRange([0xE6, 0x40]);             // ldab 0,Y
        code.AddRange([0xC1, 0xFF]);             // cmpb #$FF
        EmitRel8(0x27, "DoProgram");             // beq DoProgram (already erased)

        // Byte erase 0,Y
        code.AddRange([0xC6, 0x16, 0x7B, regBlockH, 0xF3]); // EEPROG = BYTE | ERASE | EELAT
        code.AddRange([0xC6, 0xFF, 0x6B, 0x40]);            // ldab #$FF ; stab 0,Y
        code.AddRange([0xC6, 0x17, 0x7B, regBlockH, 0xF3]); // EEPROG = BYTE | ERASE | EELAT | EEPGM
        EmitJsr("Delay21ms");
        code.AddRange([0xC6, 0x16, 0x7B, regBlockH, 0xF3]); // EEPGM = 0
        code.AddRange([0x79, regBlockH, 0xF3]);             // clr EEPROG

        Label("DoProgram");
        code.AddRange([0xA6, 0x00]);             // ldaa 0,X
        code.AddRange([0x81, 0xFF]);             // cmpa #$FF
        EmitRel8(0x27, "NextByte");              // beq NextByte (leave erased)

        // Byte program 0,Y = A
        code.AddRange([0xC6, 0x02, 0x7B, regBlockH, 0xF3]); // EEPROG = EELAT
        code.AddRange([0x6A, 0x40]);                        // staa 0,Y
        code.AddRange([0xC6, 0x03, 0x7B, regBlockH, 0xF3]); // EEPROG = EELAT | EEPGM
        EmitJsr("Delay21ms");
        code.AddRange([0xC6, 0x02, 0x7B, regBlockH, 0xF3]); // EEPGM = 0
        code.AddRange([0x79, regBlockH, 0xF3]);             // clr EEPROG

        Label("NextByte");
        code.AddRange([0x08, 0x02]);             // inx ; iny
        EmitJsr("FeedWatchdog");
        code.AddRange([0xB7, 0x64]);             // tfr y,d
        code.AddRange([0xC4, 0x3F]);             // andb #$3F
        EmitRel8(0x26, "CheckWriteEnd");         // bne CheckWriteEnd
        code.AddRange([0x86, 0x2E]);             // ldaa #'.'
        EmitJsr("SendByte");

        Label("CheckWriteEnd");
        code.AddRange([0x8D, 0x40, 0x00]);       // cpy #$4000
        EmitRel16(0x18, 0x26, "WriteLoop");      // lbne WriteLoop

        // Readback entire 2 KB EEPROM
        code.AddRange([0xCD, 0x38, 0x00]);       // ldy #$3800
        Label("ReadbackLoop");
        code.AddRange([0xA6, 0x70]);             // ldaa 1,Y+
        EmitJsr("SendByte");
        code.AddRange([0x8D, 0x40, 0x00]);       // cpy #$4000
        EmitRel8(0x26, "ReadbackLoop");          // bne ReadbackLoop

        // Poison watchdog to force clean reboot
        code.AddRange([0xCC, 0x11, 0x11, 0x7B, regBlockH, 0x17, 0x7A, regBlockH, 0x17, 0x3D]);

        Label("SendByte");
        code.AddRange([0xF6, regBlockH, 0xCC, 0x7A, regBlockH, 0xCF]); // ldab SC1SR1 ; staa SC1DRL
        EmitJsr("FeedWatchdog");
        code.AddRange([0x1F, regBlockH, 0xCC, 0x40, 0xF8, 0x3D]); // brclr SC1SR1,$40,TxBusy ; rts

        Label("RecvByte");
        EmitJsr("FeedWatchdog");
        code.AddRange([0x1F, regBlockH, 0xCC, 0x20, 0xF8]);       // brclr SC1SR1,$20,RxWait
        code.AddRange([0xB6, regBlockH, 0xCF, 0x3D]);             // ldaa SC1DRL ; rts

        Label("FeedWatchdog");
        code.AddRange([0xCC, 0x55, 0xAA, 0x7A, regBlockH, 0x17, 0x7B, regBlockH, 0x17, 0x3D]);

        Label("Delay21ms");
        code.Add(0x34);                          // pshx (preserve X pointer!)
        code.AddRange([0xCE, 0x20, 0x00]);       // ldx #$2000 (~21.5 ms @ 8 MHz)
        EmitJsr("FeedWatchdog");
        code.AddRange([0x09, 0x26, 0xFA]);       // dex ; bne -6
        code.AddRange([0x30, 0x3D]);             // pulx ; rts

        ushort baseAddr = (ushort)(entryH << 8);
        foreach (var (pos, target) in jsrFixes)
        {
            ushort addr = (ushort)(baseAddr + labels[target] - 2);
            code[pos] = (byte)(addr >> 8);
            code[pos + 1] = (byte)(addr & 0xFF);
        }
        foreach (var (pos, target) in rel8Fixes)
        {
            int rel = labels[target] - (pos + 1);
            if (rel is < -128 or > 127)
                throw new InvalidOperationException($"rel8 branch to {target} out of range: {rel}");
            code[pos] = (byte)(sbyte)rel;
        }
        foreach (var (pos, target) in rel16Fixes)
        {
            short rel = (short)(labels[target] - (pos + 2));
            code[pos] = (byte)((rel >> 8) & 0xFF);
            code[pos + 1] = (byte)(rel & 0xFF);
        }

        return [.. code];
    }

    /// <summary>
    /// Erases, writes (2 KB chunks, skip all-0xFF), and verifies one or more 32 KB Flash
    /// arrays on a 128 KB (MC68HC912DG128A / 3K91D) cluster over K-line using AN2166 timing.
    /// </summary>
    public void WriteFlashFile(string filename, string arraySpec, int? baud = null, bool allowBoot = false)
    {
        const int fullFlashSize = 8 * 0x4000; // 131072 B
        const int pageSize = 0x4000;          // 16384 B
        const int chunkSize = 0x0800;         // 2048 B

        if (!(HasLargeEeprom() || VinRegex.IsMatch(_ecuInfo)))
        {
            Log.WriteLine("WriteMarelliFlash is only supported on 128 KB (large EEPROM / DG128A) clusters.");
            throw new UnableToProceedException();
        }

        if (!File.Exists(filename))
        {
            Log.WriteLine($"File not found: {filename}");
            throw new UnableToProceedException();
        }

        byte[] image = File.ReadAllBytes(filename);
        if (image.Length != fullFlashSize)
        {
            Log.WriteLine($"Invalid Flash image size: {image.Length} bytes (expected {fullFlashSize} bytes).");
            throw new UnableToProceedException();
        }

        int[] targetArrays = arraySpec.Trim().ToLowerInvariant() switch
        {
            "0" => [0],
            "1" => [1],
            "2" => [2],
            "3" => [3],
            "all" => [0, 1, 2, 3],
            _ => throw new UnableToProceedException(),
        };

        if (targetArrays.Contains(3))
        {
            if (!allowBoot)
            {
                Log.WriteLine("Refusing to erase/write Array 3 (PPAGE 6+7, contains KWP1281 bootloader and vector table) without --allow-boot.");
                throw new UnableToProceedException();
            }

            ushort resetVec = (ushort)((image[0x1FFFE] << 8) | image[0x1FFFF]);
            if (resetVec is 0xFFFF or 0x0000)
            {
                Log.WriteLine($"Refusing to write Array 3 with invalid reset vector 0x{resetVec:X4}.");
                throw new UnableToProceedException();
            }
        }

        const byte entryH = LargeEepromEntryPoint >> 8;       // $04 -> $0400
        const byte regBlockH = LargeEepromRegisterBlock >> 8; // $20 -> $2000
        int hostBaud = baud ?? 38400;
        byte divisor = BaudToDivisor(hostBaud, 8_000_000);
        Log.WriteLine($"Flash baud: {hostBaud} (divisor ${divisor:X2}, actual {BaudFromDivisor(divisor, 8_000_000)}).");

        if (!EnterLoader(entryH, divisor, hostBaud))
        {
            return;
        }

        Log.WriteLine($"Writing Flash loader stub to cluster microcontroller (source: {filename}, arrays: {string.Join(",", targetArrays)})");
        var program = BuildWriteFlashProgram(entryH, regBlockH, divisor);
        if (!WriteMarelliBlockAndReadAck(program))
        {
            return;
        }

        var kwpCommon = _kwp1281.KwpCommon;
        var oldTimeout = kwpCommon.Interface.ReadTimeout;
        kwpCommon.Interface.ReadTimeout = 10000;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool allVerified = true;

        try
        {
            byte ready = kwpCommon.ReadByte();
            if (ready != (byte)'R')
            {
                Log.WriteLine($"Unexpected stub ready byte: 0x{ready:X2} (expected 0x52 'R').");
                _kwp1281.SetDisconnected();
                return;
            }
            Log.WriteLine("Flash stub ready ('R').");

            foreach (int array in targetArrays)
            {
                byte basePage = (byte)(array * 2);

                // 1) Erase 32 KB array + blank check (up to 3 attempts)
                bool erased = false;
                for (int attempt = 1; attempt <= 3; attempt++)
                {
                    Thread.Sleep(5);
                    byte[] eraseCmd = [(byte)'E', basePage, (byte)(~basePage)];
                    kwpCommon.WriteBytes(eraseCmd, subBatchSize: 64);

                    byte status = kwpCommon.ReadByte();
                    if (status == 0xAA)
                    {
                        Log.WriteLine($"Array {array} (PPAGE {basePage}+{basePage + 1}) erased and blank-checked OK.");
                        erased = true;
                        break;
                    }
                    Log.WriteLine($"Array {array} erase attempt {attempt}/3 returned status 0x{status:X2} (expected 0xAA).");
                    if (status != 0xEB)
                    {
                        break;
                    }
                }

                if (!erased)
                {
                    Log.WriteLine($"Aborting: failed to erase Array {array}. RAM stub left alive at {hostBaud} baud for live recovery (power-cycle to reboot).");
                    _kwp1281.SetDisconnected();
                    return;
                }

                // 2) Program both 16 KB pages in 2048 B chunks
                for (int pageOff = 0; pageOff < 2; pageOff++)
                {
                    byte ppage = (byte)(basePage + pageOff);
                    int pageBaseOffset = ppage * pageSize;
                    int chunksWritten = 0;
                    Log.Write($"Writing PPAGE {ppage}: ");

                    for (int offset = 0; offset < pageSize; offset += chunkSize)
                    {
                        bool allFF = true;
                        for (int i = 0; i < chunkSize; i++)
                        {
                            if (image[pageBaseOffset + offset + i] != 0xFF)
                            {
                                allFF = false;
                                break;
                            }
                        }
                        if (allFF)
                        {
                            Log.Write("s");
                            continue;
                        }

                        ushort dstAddr = (ushort)(0x8000 + offset);
                        byte[] packet = new byte[1 + 5 + chunkSize + 2];
                        packet[0] = (byte)'W';
                        packet[1] = ppage;
                        packet[2] = (byte)(dstAddr >> 8);
                        packet[3] = (byte)(dstAddr & 0xFF);
                        packet[4] = (byte)(chunkSize >> 8);
                        packet[5] = (byte)(chunkSize & 0xFF);
                        Buffer.BlockCopy(image, pageBaseOffset + offset, packet, 6, chunkSize);

                        ushort sum = 0;
                        for (int i = 1; i < 6 + chunkSize; i++)
                        {
                            sum += packet[i];
                        }
                        packet[6 + chunkSize] = (byte)(sum >> 8);
                        packet[6 + chunkSize + 1] = (byte)(sum & 0xFF);

                        bool chunkOk = false;
                        for (int attempt = 1; attempt <= 3; attempt++)
                        {
                            Thread.Sleep(5);
                            kwpCommon.WriteBytes(packet, subBatchSize: 64);

                            byte status = kwpCommon.ReadByte();
                            if (status == 0xAA)
                            {
                                chunkOk = true;
                                break;
                            }
                            if (status != 0xEE)
                            {
                                Log.WriteLine();
                                Log.WriteLine($"PPAGE {ppage} ${dstAddr:X4} unexpected write status 0x{status:X2}. RAM stub left alive at {hostBaud} baud for live recovery (power-cycle to reboot).");
                                _kwp1281.SetDisconnected();
                                return;
                            }
                            Log.Write("!");
                        }

                        if (!chunkOk)
                        {
                            Log.WriteLine();
                            Log.WriteLine($"Aborting: PPAGE {ppage} ${dstAddr:X4} failed checksum 3 times. RAM stub left alive at {hostBaud} baud for live recovery (power-cycle to reboot).");
                            _kwp1281.SetDisconnected();
                            return;
                        }

                        chunksWritten++;
                        Log.Write(".");
                    }
                    Log.WriteLine($" ({chunksWritten} chunks written)");
                }

                // 3) Readback verification before reboot
                for (int pageOff = 0; pageOff < 2; pageOff++)
                {
                    byte ppage = (byte)(basePage + pageOff);
                    int pageBaseOffset = ppage * pageSize;
                    Log.WriteLine($"Verifying PPAGE {ppage} (16384 B)...");

                    Thread.Sleep(5);
                    byte[] readCmd = [(byte)'R', ppage];
                    kwpCommon.WriteBytes(readCmd, subBatchSize: 64);

                    byte[] readback = new byte[pageSize];
                    kwpCommon.ReadBytes(readback, pageSize);

                    int diffCount = 0;
                    int firstDiff = -1;
                    for (int i = 0; i < pageSize; i++)
                    {
                        if (readback[i] != image[pageBaseOffset + i])
                        {
                            if (firstDiff < 0) firstDiff = i;
                            diffCount++;
                        }
                    }

                    if (diffCount == 0)
                    {
                        Log.WriteLine($"  PPAGE {ppage}: OK (16384/16384 bytes match).");
                    }
                    else
                    {
                        allVerified = false;
                        string failFile = $"marelli_flash_verify_failed_p{ppage}.bin";
                        File.WriteAllBytes(failFile, readback);
                        Log.WriteLine($"  PPAGE {ppage}: VERIFY FAILED ({diffCount} diffs, first at $8000+0x{firstDiff:X4}: exp 0x{image[pageBaseOffset + firstDiff]:X2}, got 0x{readback[firstDiff]:X2}). Saved {failFile}");
                    }
                }
            }

            sw.Stop();
            if (!allVerified)
            {
                Log.WriteLine($"Flash write FAILED verification after {sw.Elapsed.TotalSeconds:F1} s. NOT sending reboot command (RAM stub left alive at {hostBaud} baud for live recovery).");
                _kwp1281.SetDisconnected();
                return;
            }

            Thread.Sleep(5);
            kwpCommon.WriteBytes([(byte)'Q'], subBatchSize: 64);
            byte quitAck = kwpCommon.ReadByte();
            Log.WriteLine($"Quit/reboot ACK: 0x{quitAck:X2}");
            Log.WriteLine($"Flash write verified OK ({targetArrays.Length * 32768}/{targetArrays.Length * 32768} bytes match) in {sw.Elapsed.TotalSeconds:F1} s.");
        }
        catch (TimeoutException)
        {
            Log.WriteLine($"Timed out waiting for Flash stub response after {sw.Elapsed.TotalSeconds:F1} s.");
        }
        finally
        {
            kwpCommon.Interface.ReadTimeout = oldTimeout;
            _kwp1281.SetDisconnected();
        }
    }

    private static byte[] BuildWriteFlashProgram(byte entryH, byte regBlockH, byte baudDivisor)
    {
        // RAM variables ($07E0-$07ED), chunk buffer ($0800-$0FFF, 2048 B), stack @ $1FFF
        // $07E0: PPAGE, $07E1: INV_PPAGE, $07E2-$07E3: DST_ADDR,
        // $07E4-$07E5: DATA_LEN, $07E6-$07E7: CALC_SUM, $07E8-$07E9: EXP_SUM,
        // $07EA-$07EB: CNT, $07EC: ERR_FLAG, $07ED: LOOP_CNT
        var code = new List<byte> { entryH, 0x00 };
        var labels = new Dictionary<string, int>();
        var rel8Fixes = new List<(int pos, string target)>();
        var rel16Fixes = new List<(int pos, string target)>();
        var jsrFixes = new List<(int pos, string target)>();

        void Label(string name) => labels[name] = code.Count;
        void EmitJsr(string target)
        {
            code.Add(0x16);
            jsrFixes.Add((code.Count, target));
            code.AddRange([0x00, 0x00]);
        }
        void EmitRel8(byte opcode, string target)
        {
            code.Add(opcode);
            rel8Fixes.Add((code.Count, target));
            code.Add(0x00);
        }
        void EmitRel16(byte op2, string target)
        {
            code.AddRange([0x18, op2]);
            rel16Fixes.Add((code.Count, target));
            code.AddRange([0x00, 0x00]);
        }

        // Disable interrupts, kick COP, configure SCI0 baud, send 'R'
        code.AddRange([0x14, 0x50]); // orcc #$50
        EmitJsr("FeedWatchdog");
        code.AddRange([0xC7, 0x7B, regBlockH, 0xC8]);              // clrb ; stab SC0BDH
        code.AddRange([0xC6, baudDivisor, 0x7B, regBlockH, 0xC9]); // ldab #div ; stab SC0BDL
        EmitJsr("SetTx");
        code.AddRange([0x86, (byte)'R']);
        EmitJsr("SendByte");

        Label("CmdLoop");
        EmitJsr("SetRx");
        EmitJsr("RecvByte");
        code.AddRange([0x81, (byte)'E']);
        EmitRel16(0x27, "CmdErase"); // lbeq CmdErase
        code.AddRange([0x81, (byte)'W']);
        EmitRel16(0x27, "CmdWrite"); // lbeq CmdWrite
        code.AddRange([0x81, (byte)'R']);
        EmitRel16(0x27, "CmdRead");  // lbeq CmdRead
        code.AddRange([0x81, (byte)'Q']);
        EmitRel16(0x27, "CmdQuit");  // lbeq CmdQuit

        // Unknown command -> 0xEE
        EmitJsr("SetTx");
        code.AddRange([0x86, 0xEE]);
        EmitJsr("SendByte");
        EmitRel16(0x20, "CmdLoop");  // lbra CmdLoop

        // ---------------- 'Q': Quit & Reboot ----------------
        Label("CmdQuit");
        EmitJsr("SetTx");
        code.AddRange([0x86, 0xAA]);
        EmitJsr("SendByte");
        code.AddRange([0xCC, 0x11, 0x11, 0x7B, regBlockH, 0x17, 0x7A, regBlockH, 0x17, 0x3D]);

        // ---------------- 'R': Read 16 KB page ----------------
        Label("CmdRead");
        EmitJsr("RecvByte");
        code.AddRange([0x7A, 0x07, 0xE0]); // staa PPAGE_VAR
        EmitJsr("SetTx");
        code.AddRange([0xB6, 0x07, 0xE0, 0x7A, regBlockH, 0xFF]); // PPAGE = A
        code.AddRange([0xCE, 0x80, 0x00]); // ldx #$8000
        Label("ReadLoop");
        code.AddRange([0xA6, 0x30]);       // ldaa 1,X+
        EmitJsr("SendByte");
        code.AddRange([0x8E, 0xC0, 0x00]); // cpx #$C000
        EmitRel8(0x26, "ReadLoop");
        EmitRel16(0x20, "CmdLoop");

        // ---------------- 'E': Erase 32 KB array + blank check ----------------
        Label("CmdErase");
        EmitJsr("RecvByte");
        code.AddRange([0x7A, 0x07, 0xE0]); // PPAGE_VAR
        EmitJsr("RecvByte");
        code.AddRange([0x7A, 0x07, 0xE1]); // INV_PPAGE
        EmitJsr("SetTx");

        // Validate (ppage ^ inv) == 0xFF, ppage <= 7, (ppage & 1) == 0
        code.AddRange([0xB6, 0x07, 0xE0]);
        code.AddRange([0xB8, 0x07, 0xE1]); // eora INV_PPAGE
        code.AddRange([0x81, 0xFF]);       // cmpa #$FF
        EmitRel16(0x26, "EraseBad");
        code.AddRange([0xB6, 0x07, 0xE0]);
        code.AddRange([0x81, 0x07]);       // cmpa #$07
        EmitRel16(0x22, "EraseBad");       // bhi EraseBad
        code.AddRange([0x85, 0x01]);       // bita #$01
        EmitRel16(0x26, "EraseBad");

        // Clear BOOTP unconditionally (FEEMCR=0x01 protects upper 8 KB of each 32 KB array)
        code.AddRange([0x79, regBlockH, 0xF5]); // clr FEEMCR
        code.AddRange([0xB6, 0x07, 0xE0, 0x7A, regBlockH, 0xFF]); // PPAGE = basePage

        // AN2166 mass erase
        code.AddRange([0x86, 0x02, 0x7A, regBlockH, 0xF7]); // FEECTL = ERAS (0x02)
        code.AddRange([0xCC, 0xFF, 0xFF, 0x7C, 0x80, 0x00]); // std $8000 (latch array)
        code.AddRange([0xCE, 0x00, 0x20]);                  // 16 us (t_nvs >= 10 us)
        EmitJsr("DelayUs");
        code.AddRange([0x86, 0x0A, 0x7A, regBlockH, 0xF7]); // FEECTL = ERAS | HVEN (0x0A)

        // Wait ~220 ms with COP feed every 1 ms (32 KB array needs >100 ms)
        code.AddRange([0x86, 0xDC, 0x7A, 0x07, 0xED]); // LOOP_CNT = 220
        Label("EraseWaitLoop");
        EmitJsr("FeedWatchdog");
        code.AddRange([0xCE, 0x07, 0xD0]); // ldx #2000 (1 ms @ 8 MHz)
        EmitJsr("DelayUs");
        code.AddRange([0x73, 0x07, 0xED]); // dec LOOP_CNT
        EmitRel8(0x26, "EraseWaitLoop");

        code.AddRange([0x86, 0x08, 0x7A, regBlockH, 0xF7]); // FEECTL = HVEN (ERAS=0)
        code.AddRange([0xCE, 0x01, 0x90]);                  // 200 us (t_nvh1 >= 100 us)
        EmitJsr("DelayUs");
        code.AddRange([0x79, regBlockH, 0xF7]);             // clr FEECTL (HVEN=0)
        code.AddRange([0xCE, 0x00, 0x14]);                  // 10 us (t_rcv >= 1 us)
        EmitJsr("DelayUs");

        // Blank-check both 16 KB pages of the array
        code.AddRange([0x86, 0x02, 0x7A, 0x07, 0xED]); // LOOP_CNT = 2 pages
        Label("BlankPageLoop");
        code.AddRange([0xB6, 0x07, 0xE0, 0x7A, regBlockH, 0xFF]); // PPAGE = current
        code.AddRange([0xCD, 0x80, 0x00]); // ldy #$8000
        Label("BlankWordLoop");
        EmitJsr("FeedWatchdog");
        code.AddRange([0xEC, 0x40]);       // ldd 0,Y
        code.AddRange([0x8C, 0xFF, 0xFF]); // cpd #$FFFF
        EmitRel8(0x26, "BlankFail");
        code.AddRange([0x02, 0x02]);       // iny ; iny
        code.AddRange([0x8D, 0xC0, 0x00]); // cpy #$C000
        EmitRel8(0x26, "BlankWordLoop");
        code.AddRange([0x72, 0x07, 0xE0]); // inc PPAGE_VAR
        code.AddRange([0x73, 0x07, 0xED]); // dec LOOP_CNT
        EmitRel8(0x26, "BlankPageLoop");

        code.AddRange([0x86, 0xAA]);
        EmitJsr("SendByte");
        EmitRel16(0x20, "CmdLoop");

        Label("BlankFail");
        code.AddRange([0x86, 0xEB]);
        EmitJsr("SendByte");
        EmitRel16(0x20, "CmdLoop");

        Label("EraseBad");
        code.AddRange([0x86, 0xEE]);
        EmitJsr("SendByte");
        EmitRel16(0x20, "CmdLoop");

        // ---------------- 'W': Write chunk (<= 2048 B) ----------------
        Label("CmdWrite");
        code.AddRange([0xCC, 0x00, 0x00, 0x7C, 0x07, 0xE6]); // CALC_SUM = 0
        code.AddRange([0x79, 0x07, 0xEC]);                   // ERR_FLAG = 0

        // Receive 5 header bytes and accumulate CALC_SUM
        foreach (ushort varAddr in new ushort[] { 0x07E0, 0x07E2, 0x07E3, 0x07E4, 0x07E5 })
        {
            EmitJsr("RecvByte");
            code.AddRange([0x7A, (byte)(varAddr >> 8), (byte)(varAddr & 0xFF)]);
            EmitJsr("AddSum");
        }

        // Validate DATA_LEN (1..2048, even) and store into CNT
        code.AddRange([0xFC, 0x07, 0xE4]);       // ldd DATA_LEN
        code.AddRange([0x7C, 0x07, 0xEA]);       // std CNT
        EmitRel8(0x27, "WLenBad");               // beq WLenBad
        code.AddRange([0x8C, 0x08, 0x00]);       // cpd #$0800
        EmitRel8(0x22, "WLenBad");               // bhi WLenBad
        code.AddRange([0xC5, 0x01]);             // bitb #$01
        EmitRel8(0x27, "WLenOk");                // beq WLenOk
        Label("WLenBad");
        code.AddRange([0x86, 0x01, 0x7A, 0x07, 0xEC]); // ERR_FLAG = 1
        Label("WLenOk");

        // Receive DATA_LEN bytes (store only while X < $1000)
        code.AddRange([0xFC, 0x07, 0xEA]);
        EmitRel8(0x27, "WRecvDone");             // beq if len == 0
        code.AddRange([0xCE, 0x08, 0x00]);       // ldx #$0800
        Label("WRecvLoop");
        EmitJsr("RecvByte");
        EmitJsr("AddSum");
        code.AddRange([0x8E, 0x10, 0x00]);       // cpx #$1000
        EmitRel8(0x24, "WSkipStore");            // bhs WSkipStore
        code.AddRange([0x6A, 0x30]);             // staa 1,X+
        Label("WSkipStore");
        code.AddRange([0xFC, 0x07, 0xEA]);
        code.AddRange([0x83, 0x00, 0x01]);       // subd #1
        code.AddRange([0x7C, 0x07, 0xEA]);
        EmitRel8(0x26, "WRecvLoop");
        Label("WRecvDone");

        // Receive 2-byte big-endian expected checksum
        EmitJsr("RecvByte");
        code.AddRange([0x7A, 0x07, 0xE8]);
        EmitJsr("RecvByte");
        code.AddRange([0x7A, 0x07, 0xE9]);

        EmitJsr("SetTx");

        // Validate ERR_FLAG == 0, CALC_SUM == EXP_SUM, PPAGE <= 7, DST in $8000..$BFFE & even
        code.AddRange([0xB6, 0x07, 0xEC]);
        EmitRel16(0x26, "WriteBad");
        code.AddRange([0xFC, 0x07, 0xE6]);
        code.AddRange([0xB3, 0x07, 0xE8]);       // cpd EXP_SUM
        EmitRel16(0x26, "WriteBad");
        code.AddRange([0xB6, 0x07, 0xE0]);
        code.AddRange([0x81, 0x07]);
        EmitRel16(0x22, "WriteBad");
        code.AddRange([0xFC, 0x07, 0xE2]);       // ldd DST_ADDR
        code.AddRange([0x8C, 0x80, 0x00]);
        EmitRel16(0x25, "WriteBad");             // bcs (< $8000)
        code.AddRange([0x8C, 0xBF, 0xFE]);
        EmitRel16(0x22, "WriteBad");             // bhi (> $BFFE)
        code.AddRange([0xC5, 0x01]);             // bitb #$01
        EmitRel16(0x26, "WriteBad");

        // Clear BOOTP unconditionally (FEEMCR=0x01 protects upper 8 KB of each 32 KB array)
        code.AddRange([0x79, regBlockH, 0xF5]);  // clr FEEMCR
        code.AddRange([0xB6, 0x07, 0xE0, 0x7A, regBlockH, 0xFF]); // PPAGE = A

        // Program loop (AN2166 word program @ 8 MHz)
        code.AddRange([0xCE, 0x08, 0x00]);       // ldx #$0800
        code.AddRange([0xFD, 0x07, 0xE2]);       // ldy DST_ADDR
        code.AddRange([0xFC, 0x07, 0xE4]);       // ldd DATA_LEN
        code.Add(0x44);                          // lsrd (word count)
        code.AddRange([0x7C, 0x07, 0xEA]);       // std CNT

        Label("ProgLoop");
        code.AddRange([0xFC, 0x07, 0xEA]);
        EmitRel8(0x27, "ProgDone");
        code.AddRange([0x83, 0x00, 0x01]);
        code.AddRange([0x7C, 0x07, 0xEA]);
        EmitJsr("FeedWatchdog");
        code.AddRange([0xEC, 0x00]);             // ldd 0,X
        code.AddRange([0xAC, 0x40]);             // cpd 0,Y
        EmitRel8(0x27, "ProgNext");              // already matches

        code.AddRange([0x86, 0x01, 0x7A, regBlockH, 0xF7]); // 1. FEECTL = PGM (0x01)
        code.AddRange([0x6C, 0x40]);                        // 2. std 0,Y (dummy latch)
        code.AddRange([0xC6, 0x20, 0x53, 0x26, 0xFD]);      // 3. t_nvs = 16 us (32*0.5 us)
        code.AddRange([0x86, 0x09, 0x7A, regBlockH, 0xF7]); // 4. FEECTL = PGM|HVEN (0x09)
        code.AddRange([0xC6, 0x14, 0x53, 0x26, 0xFD]);      // 5. t_pgs = 10 us (20*0.5 us)
        code.AddRange([0xEC, 0x00, 0x6C, 0x40]);            // 6. ldd 0,X ; std 0,Y
        code.AddRange([0xC6, 0x3C, 0x53, 0x26, 0xFD]);      // 7. t_fpgm = 30 us (60*0.5 us)
        code.AddRange([0x86, 0x08, 0x7A, regBlockH, 0xF7]); // 8. FEECTL = HVEN (PGM=0)
        code.AddRange([0xC6, 0x14, 0x53, 0x26, 0xFD]);      // 9. t_nvh = 10 us (20*0.5 us)
        code.AddRange([0x79, regBlockH, 0xF7]);             // 10. clr FEECTL (HVEN=0)
        code.AddRange([0xC6, 0x0C, 0x53, 0x26, 0xFD]);      // 11. t_rcv = 6 us (12*0.5 us)

        Label("ProgNext");
        code.AddRange([0x08, 0x08, 0x02, 0x02]); // inx; inx; iny; iny
        EmitRel8(0x20, "ProgLoop");

        Label("ProgDone");
        code.AddRange([0x86, 0xAA]);
        EmitJsr("SendByte");
        EmitRel16(0x20, "CmdLoop");

        Label("WriteBad");
        code.AddRange([0x86, 0xEE]);
        EmitJsr("SendByte");
        EmitRel16(0x20, "CmdLoop");

        // ---------------- Subroutines ----------------
        Label("SetTx");
        code.AddRange([0xC6, 0x08, 0x7B, regBlockH, 0xCB, 0x3D]);

        Label("SetRx");
        code.AddRange([0xF6, regBlockH, 0xCC]);                   // clear RDRF/OR
        code.AddRange([0xF6, regBlockH, 0xCF]);
        code.AddRange([0xC6, 0x04, 0x7B, regBlockH, 0xCB, 0x3D]);

        Label("AddSum");
        code.AddRange([0x36]);                   // psha
        code.AddRange([0xB7, 0x01, 0x87]);       // tfr a,b ; clra
        code.AddRange([0xF3, 0x07, 0xE6]);       // addd CALC_SUM
        code.AddRange([0x7C, 0x07, 0xE6]);       // std CALC_SUM
        code.AddRange([0x32, 0x3D]);             // pula ; rts

        Label("SendByte");
        code.AddRange([0xF6, regBlockH, 0xCC, 0x7A, regBlockH, 0xCF]);
        EmitJsr("FeedWatchdog");
        code.AddRange([0x1F, regBlockH, 0xCC, 0x40, 0xF8, 0x3D]);

        Label("RecvByte");
        EmitJsr("FeedWatchdog");
        code.AddRange([0x1F, regBlockH, 0xCC, 0x20, 0xF8]);
        code.AddRange([0xB6, regBlockH, 0xCF, 0x3D]);

        Label("FeedWatchdog");
        code.AddRange([0xCC, 0x55, 0xAA, 0x7A, regBlockH, 0x17, 0x7B, regBlockH, 0x17, 0x3D]);

        Label("DelayUs");
        code.AddRange([0x09, 0x26, 0xFD, 0x3D]); // dex ; bne -3 ; rts

        ushort baseAddr = (ushort)(entryH << 8);
        foreach (var (pos, target) in jsrFixes)
        {
            ushort addr = (ushort)(baseAddr + labels[target] - 2);
            code[pos] = (byte)(addr >> 8);
            code[pos + 1] = (byte)(addr & 0xFF);
        }
        foreach (var (pos, target) in rel8Fixes)
        {
            int rel = labels[target] - (pos + 1);
            if (rel is < -128 or > 127)
                throw new InvalidOperationException($"rel8 branch to {target} out of range: {rel}");
            code[pos] = (byte)(sbyte)rel;
        }
        foreach (var (pos, target) in rel16Fixes)
        {
            short rel = (short)(labels[target] - (pos + 2));
            code[pos] = (byte)((rel >> 8) & 0xFF);
            code[pos + 1] = (byte)(rel & 0xFF);
        }

        // Guard: stub must fit below $07E0 (max 992 bytes + 2B load addr = 994 B)
        if (code.Count > 2 + 0x03E0)
            throw new InvalidOperationException($"Flash stub too large: {code.Count - 2} bytes (max 992 bytes).");

        return [.. code];
    }

    /// <summary>
    /// Builds the RAM program that dumps all eight 16 KB flash pages through the PPAGE
    /// window, then reads the fixed page 6/7 mappings for the bank-switch self-check.
    /// The first two bytes of the returned array are the load address.
    /// </summary>
    private static byte[] BuildBankedFlashProgram(
        byte entryH, byte regBlockH, byte baudDivisor)
    {
        const byte ppageOffset = 0xFF; // DG128A: PPAGE is at register base + $FF

        return
        [
            entryH, 0x00, // Address $xx00

            0x14, 0x50,                     // orcc #$50
            0x07, 0x58,                     // bsr FeedWatchdog

            // Set baud rate to 9600
            0xC7,                           // clrb
            0x7B, regBlockH, 0xC8,          // stab SC1BDH
            0xC6, baudDivisor,              // ldab #<dump divisor>
            0x7B, regBlockH, 0xC9,          // stab SC1BDL

            // Enable transmit, disable UART interrupts
            0xC6, 0x08,                     // ldab #$08
            0x7B, regBlockH, 0xCB,          // stab SC1CR2

            // Dump pages 0-7 through the $8000-$BFFF window
            0xCD, 0x00, 0x00,               // ldy #$0000
            // PageLoop:
            0xB7, 0x61,                     // tfr y,b
            0x7B, regBlockH, ppageOffset,   // stab PPAGE
            0xCE, 0x80, 0x00,               // ldx #$8000
            // WindowSend:
            0xA6, 0x30,                     // ldaa 1,X+
            0x07, 0x2D,                     // bsr SendByte
            0x8E, 0xC0, 0x00,               // cpx #$C000
            0x26, 0xF7,                     // bne WindowSend
            0x02,                           // iny
            0x8D, 0x00, 0x08,               // cpy #$0008
            0x26, 0xE9,                     // bne PageLoop

            // Self-check: page 6 via the fixed $4000-$7FFF mapping
            0xCE, 0x40, 0x00,               // ldx #$4000
            // Fixed6Send:
            0xA6, 0x30,                     // ldaa 1,X+
            0x07, 0x1B,                     // bsr SendByte
            0x8E, 0x80, 0x00,               // cpx #$8000
            0x26, 0xF7,                     // bne Fixed6Send

            // Self-check: page 7 via the fixed $C000-$FFFF mapping
            0xCE, 0xC0, 0x00,               // ldx #$C000
            // Fixed7Send:
            0xA6, 0x30,                     // ldaa 1,X+
            0x07, 0x0F,                     // bsr SendByte
            0x8E, 0x00, 0x00,               // cpx #$0000 (end $10000 wraps)
            0x26, 0xF7,                     // bne Fixed7Send

            // Poison the watchdog to force a reboot
            0xCC, 0x11, 0x11,               // ldd #$1111
            0x7B, regBlockH, 0x17,          // stab COPRST
            0x7A, regBlockH, 0x17,          // staa COPRST
            0x3D,                           // rts

            // SendByte:
            0xF6, regBlockH, 0xCC,          // ldab SC1SR1
            0x7A, regBlockH, 0xCF,          // staa SC1DRL
            // TxBusy:
            0x07, 0x06,                     // bsr FeedWatchdog
            // Loop until TC (Transmit Complete) bit is set
            0x1F, regBlockH, 0xCC, 0x40, 0xF9,   // brclr SC1SR1,$40,TxBusy
            0x3D,                           // rts

            // FeedWatchdog:
            0xCC, 0x55, 0xAA,               // ldd #$55AA
            0x7A, regBlockH, 0x17,          // staa COPRST
            0x7B, regBlockH, 0x17,          // stab COPRST
            0x3D,                           // rts
        ];
    }

    /// <summary>
    /// Dumps the flat 60 KB flash of the small-EEPROM (68HC912D60A-class) clusters.
    /// $1000-$FFFF is flash; the low 4 KB is RAM, registers and EEPROM.
    /// </summary>
    private string DumpFlatFlash(string filename, byte baudDivisor, int hostBaud)
    {
        const byte entryH = SmallEepromEntryPoint >> 8; // upload and run at $0200
        const byte regBlockH = SmallEepromRegisterBlock >> 8; // registers at $0800
        const ushort start = 0x1000;   // first flash byte on this part
        const ushort count = 0xF000;   // $1000-$FFFF; end $10000 wraps to $0000

        if (!EnterLoader(entryH, baudDivisor, hostBaud))
        {
            return string.Empty;
        }

        Log.WriteLine("Writing flash dump program to cluster microcontroller");
        Log.WriteLine($"(Entry: ${entryH:X2}00, RegBlock: ${regBlockH:X2}00, Start: ${start:X4}, Count: ${count:X4})");

        var program = BuildFlatDumpProgram(entryH, regBlockH, start, count, baudDivisor);
        if (!WriteMarelliBlockAndReadAck(program))
        {
            return string.Empty;
        }

        Log.WriteLine("Receiving flash dump");
        var mem = ReadDumpBytes(count);

        File.WriteAllBytes(filename, mem);
        Log.WriteLine($"Saved flash dump to {filename}");

        Log.WriteLine("Done");

        _kwp1281.SetDisconnected(); // Don't try to send EndCommunication block

        return filename;
    }

    private void SendUnlockFrame()
    {
        Log.WriteLine("Switching to 10400 baud.");
        _kwp1281.KwpCommon.Interface.SetBaudRate(10400);
        Thread.Sleep(50);

        byte[] secret;
        if (_ecuInfo.Contains("M73 D02", StringComparison.Ordinal))
        {
            secret = [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];
        }
        else
        {
            secret = [(byte)'G', (byte)'O', (byte)'U', (byte)'R', (byte)'O', (byte)'N'];
        }

        // Any values for p0/p1 will work as long as hi/lo are calculated correctly
        byte p0 = 0;
        byte p1 = 0;
        var p = secret[p0 % 6] * secret[5 - (p1 % 6)];
        byte hi = (byte)(secret[p1 % 6] ^ (p >> 8));
        byte lo = (byte)((secret[5 - (p0 % 6)] + (p & 0xFF)) & 0xFF);

        byte[] unlockFrame =
        [
            0x0A, // Marker byte (the loader discards all bytes until it receives an 0x0A)
            p0,
            p1,
            hi,
            lo,
            0x00, 0x00, 0x00, // Unused
            0xFF, // Written to EEPROM location $3FFC
            0x00, 0x00, // Unused
        ];

        Log.WriteLine("Writing 11-byte unlock frame.");
        foreach (var b in unlockFrame)
        {
            _kwp1281.KwpCommon.WriteByte(b);
        }

        Log.WriteLine("Switching to 9600 baud.");
        _kwp1281.KwpCommon.Interface.SetBaudRate(9600);
        Thread.Sleep(300);
    }

    private bool WriteLoaderHeaderBlock(byte entryH, byte baudDivisor)
    {
        Log.WriteLine("Writing loader header block to cluster microcontroller");
        var data = new byte[]
        {
            0x00, 0x01, // Block count (1)
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, // Unused
            0x50, // inter-byte ACK delay
            0x50, // initial ACK delay
            baudDivisor, // new baud divisor (SC1BDL)
            entryH, 0x00, // Entry point $xx00
        };
        if (!WriteMarelliBlockAndReadAck(data))
        {
            return false;
        }

        return true;
    }

    private bool WriteMarelliBlockAndReadAck(byte[] data)
    {
        var kwpCommon = _kwp1281.KwpCommon;

        var count = (ushort)(data.Length + 2); // Count includes 2-byte checksum
        var countH = (byte)(count / 256);
        var countL = (byte)(count % 256);
        kwpCommon.WriteByte(countH);
        kwpCommon.WriteByte(countL);

        var sum = (ushort)(countH + countL);
        foreach (var b in data)
        {
            kwpCommon.WriteByte(b);
            sum += b;
        }
        kwpCommon.WriteByte((byte)(sum / 256));
        kwpCommon.WriteByte((byte)(sum % 256));

        var expectedAck = new byte[] { 0x03, 0x09, 0x00, 0x0C };

        Log.WriteLine("Receiving ACK");
        var ack = new List<byte>();
        for (int i = 0; i < 4; i++)
        {
            var b = kwpCommon.ReadByte();
            ack.Add(b);
        }
        if (!ack.SequenceEqual(expectedAck))
        {
            Log.WriteLine($"Expected ACK but received {Utils.Dump(ack)}");
            return false;
        }

        return true;
    }

    /// <summary>
    /// SCI baud = bus / (16 * divisor), with SC1BDH = 0 and the divisor in SC1BDL.
    /// The 60 KB and 128 KB Marelli parts run an 8 MHz bus.
    /// </summary>
    private static byte BaudToDivisor(int baud, int busClock)
    {
        int divisor = (int)Math.Round((double)busClock / (16 * baud));
        return (byte)Math.Clamp(divisor, 1, 255);
    }

    private static int BaudFromDivisor(byte divisor, int busClock) =>
        (int)Math.Round((double)busClock / (16 * divisor));

    private readonly string[] _smallEepromEcus =
    [
        "1C0919861A",   // Beetle 1C0919861AX M73 V26"
        "1C0919861C",   // KOMBI+WEGFAHRS. M73 V23
        "1C0920800",    // Beetle 1C0920800C M73 V07
        "1C0920806",    // Beetle 1C0920806G M73 V03
        "1C0920901",    // Beetle 1C0920901C M73 V07
        "1C0920905",    // Beetle 1C0920905F M73 V03
        "1C0920906",    // Beetle 1C0920906A, 1C0920906F M73 V03
        "8N1919860C  KOMBI+WEGFAHRS. M73 D22",  // Audi TT
        "8N1919860C  KOMBI+WEGFAHRS. M73 D23",  // Audi TT
        "8N1920880A  KOMBI+WEGFAHRS. M73 D24",  // Audi TT
        "8N1919880E  KOMBI+WEGFAHRS. M73 D23",  // Audi TT
        "8N1920930B  KOMBI+WEGFAHRS. M73 D23",  // Audi TT
    ];

    private bool HasSmallEeprom() => _smallEepromEcus.Any(model => _ecuInfo.Contains(model));

    private readonly string[] _largeEepromEcus =
    [
        "1C0920820F",   // KOMBI+WEGFAHRS. M73 V08 (Beetle 2002, Australia)
        "1C0920821",    // KOMBI+WEGFAHRS. M73 V08 (Beetle 2003)
        "1C0920851M",   // KOMBI+WEGFAHRS. M73 V02 (Beetle)
        "1C0920921",    // Beetle 1C0920921G M73 V08
        "1C0920940C",   // KOMBI+WEGFAHRS. M73 V05
        "1C0920941",    // Beetle 1C0920941LX M73 V03
        "1C0920951",    // Beetle 1C0920951A M73 V02
        "8D0920900M  KOMBI+WEGFAHRS. M73",      // D55 (2001 Audi A4 B5)
        "8D0920900R  KOMBI+WEGFAHRS. M73",      // D54 (Audi A4 B5 2001)
        "8L0920900B  KOMBI+WEGFAHRS. M73",      // D13 (Audi A3 8L 2002, ASZ diesel engine)
        "8L0920900E  KOMBI+WEGFAHRS. M73",      // D56
        "8L0920900F  KOMBI+WEGFAHRS. M73 D55",  // Audi A3
        "8N1919860C  KOMBI+WEGFAHRS. M73 D29",  // Audi TT
        "8N1919880E  KOMBI+WEGFAHRS. M73 D26",  // Audi TT
        "8N1919880E  KOMBI+WEGFAHRS. M73 D29",  // Audi TT
        "8N1919880E  KOMBI+WEGFAHRS. M73 D30",  // Audi TT
        "8N1920860J  KOMBI+WEGFAHRS. M73 D56",  // Audi TT
        "8N1920880D  KOMBI+WEGFAHRS. M73 D10",  // Audi TT
        "8N1920880H  KOMBI+WEGFAHRS. M73 D53",  // Audi TT
        "8N1920880H  KOMBI+WEGFAHRS. M73 D56",  // Audi TT
        "8N1920930E  KOMBI+WEGFAHRS. M73 D10",  // Audi TT
        "8N1920930J  KOMBI+WEGFAHRS. M73 D56",  // Audi TT
        "8N1920930Q  KOMBI+WEGFAHRS. M73 D14",  // Audi TT
        "8N1920980   KOMBI+WEGFAHRS. M73 D02",  // Audi TT (needs 0xFF unlock frame)
        "8N1920980A  KOMBI+WEGFAHRS. M73 D04",  // Audi TT (needs unlock frame)
        "8N1920980E  KOMBI+WEGFAHRS. M73 D14",  // Audi TT
        "8N2919910A  KOMBI+WEGFAHRS. M73 D29",  // Audi TT
        "8N2920930C  KOMBI+WEGFAHRS. M73 D55",  // Audi TT
        "8N2920930E  KOMBI+WEGFAHRS. M73 D02",  // Audi TT (needs 0xFF unlock frame)
        "8N2920930G  KOMBI+WEGFAHRS. M73 D07",  // Audi TT (needs unlock frame)
        "8N2920930G  KOMBI+WEGFAHRS. M73 D08",  // Audi TT (needs unlock frame)
        "8N2920980A  KOMBI+WEGFAHRS. M73 D14",  // Audi TT
    ];

    private bool HasLargeEeprom() => _largeEepromEcus.Any(model => _ecuInfo.Contains(model));

    /// <summary>
    /// Search for the SKC using the 2 methods described here:
    /// https://github.com/gmenounos/kw1281test/issues/50#issuecomment-1770255129
    /// </summary>
    public static ushort? GetSkc(byte[] buf)
    {
        // If the EEPROM contains a 14-digit Immobilizer ID then the SKC should be immediately prior to that
        var immoIdOffset = FindImmobilizerId(buf);
        if (immoIdOffset is >= 2)
        {
            return Utils.GetShortBE(buf, immoIdOffset.Value-2);
        }

        // Otherwise search for 00,01,0F or 00,02,0F or 00,03,0F or 00,04,0F and the SKC should be immediately prior
        var keyCountOffset = FindKeyCount(buf);
        if (keyCountOffset is >= 2)
        {
            return Utils.GetShortBE(buf, keyCountOffset.Value-2);
        }

        return null;
    }

    /// <summary>
    /// Search the buffer for a 14 byte long string of uppercase letters and numbers beginning with VWZ or AUZ
    /// </summary>
    private static int? FindImmobilizerId(IReadOnlyList<byte> buf)
    {
        for (var i = 0; i <= buf.Count - 14; i++)
        {
            if (!(buf[i] == 'V' && buf[i + 1] == 'W') &&
                !(buf[i] == 'A' && buf[i + 1] == 'U'))
            {
                continue;
            }

            if (buf[i + 2] != 'Z')
            {
                continue;
            }

            var isValid = true;
            for (var j = 3; j < 14; j++)
            {
                var b = buf[i + j];
                if (b is >= (byte)'0' and <= (byte)'9' or >= (byte)'A' and <= (byte)'Z')
                {
                    continue;
                }

                isValid = false;
                break;
            }

            if (isValid)
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>
    /// Search the buffer for the 3 byte sequence
    /// 00,01,0F or 00,02,0F or 00,03,0F or 00,04,0F (preferred)
    /// or 00,00,0F.
    /// (2nd digit is probably the number of keys)
    /// </summary>
    private static int? FindKeyCount(IReadOnlyList<byte> buf)
    {
        for (var i = 0; i <= buf.Count - 3; i++)
        {
            if (buf[i] != 0)
            {
                continue;
            }

            if (buf[i + 1] is < 1 or > 4)
            {
                continue;
            }

            if (buf[i + 2] != 0x0F)
            {
                continue;
            }

            return i;
        }

        for (var i = 0; i <= buf.Count - 3; i++)
        {
            if (buf[i] != 0)
            {
                continue;
            }

            if (buf[i + 1] != 0)
            {
                continue;
            }

            if (buf[i + 2] != 0x0F)
            {
                continue;
            }

            return i;
        }

        return null;
    }

    private readonly IKW1281Dialog _kwp1281;
    private readonly string _ecuInfo;

    public MarelliCluster(IKW1281Dialog kwp1281, string ecuInfo)
    {
        _kwp1281 = kwp1281;
        _ecuInfo = ecuInfo;
    }

    [GeneratedRegex(
        @"\b[A-HJ-NPR-Z0-9]{17}\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VINRegex();

    public void Reset()
    {
        throw new NotImplementedException();
    }

    public void WriteEeprom(uint? address, byte[] bytes)
    {
        if ((address ?? 0) != 0 || bytes.Length != LargeEepromSize)
        {
            Log.WriteLine($"MarelliCluster.WriteEeprom requires a full {LargeEepromSize}-byte image starting at address 0x0000.");
            throw new UnableToProceedException();
        }

        WriteEepromImage(bytes);
    }
}
