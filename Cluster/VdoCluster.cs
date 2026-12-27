using BitFab.KW1281Test.Blocks;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace BitFab.KW1281Test.Cluster;

internal class VdoCluster : ICluster
{
    public void UnlockForEepromReadWrite()
    {
        var (isUnlocked, softwareVersion) = Unlock();
        if (!isUnlocked)
        {
            Log.WriteLine("Unknown cluster software version. EEPROM access will likely fail.");
        }

        var requiresSeedKey = RequiresSeedKey();
        if (!requiresSeedKey)
        {
            Log.WriteLine(
                "Cluster is unlocked for ROM/EEPROM access. Skipping Seed/Key login.");
            return;
        }

        SeedKeyAuthenticate();

        requiresSeedKey = RequiresSeedKey();
        if (requiresSeedKey)
        {
            Log.WriteLine("Seed/Key authentication failed to unlock cluster.");

            var stackSmashSucceed = TryStackSmash(softwareVersion);
            if (!stackSmashSucceed)
            {
                return;
            }

            requiresSeedKey = RequiresSeedKey();
            if (requiresSeedKey)
            {
                Log.WriteLine("Stack exploit failed to unlock cluster.");
            }
        }

        if (!requiresSeedKey)
        {
            Log.WriteLine("Cluster is unlocked for ROM/EEPROM access.");
        }
    }

    /// <summary>
    /// Stack exploits for specific ROMs
    /// </summary>
    private static readonly Dictionary<string, (byte[] search, byte[] replace)> _stackExploits = new()
    {
        ["K5MJ07HH 09.00"] =
        (
            [0x4E, 0xE0, 0xE6, 0x21, 0x01, 0x01, 0x9A],
            [0xE8, 0x21, 0x03, 0xC2, 0xE1, 0x00, 0x00]
        ),
        ["K5MJ07LM 08.10"] =
        (
            [0x73, 0xBC, 0xE6, 0x21, 0x01, 0x0A, 0xA4],
            [0x7B, 0xA8]
        ),
        ["KB5M07HH 08.10"] =
        (
            [0xCF, 0xDB, 0x33, 0x21, 0x01, 0x79, 0x9B],
            [0xF4, 0xC8]
        ),
        ["KB5M07HH 09.00"] =
        (
            [0xCF, 0xDB, 0x33, 0x21, 0x01, 0x79, 0x9B],
            [0xF4, 0xC8]
        ),
        ["VQMJ07HH 08.40"] =
        (
            [0x93, 0xDE, 0xE6, 0x21, 0x01, 0x4F, 0x99],
            [0xE8, 0x21, 0x03, 0x0F, 0xDC, 0xE8, 0x21, 0x01, 0x4F, 0x99]
        ),
        ["VQMJ07LM 08.40"] =
        (
            [0xE6, 0x21, 0x01],
            [0xB4, 0xCF, 0xE6, 0x21, 0x01]
        ),
        ["VQMJ07LM 09.00"] =
        (
            [0xE6, 0x21, 0x01],
            [0xB4, 0xCF, 0xE6, 0x21, 0x01]
        ),
    };

    /// <summary>
    /// Try overwriting a specific return value on the stack with one that sets the access level to
    /// 7.
    /// </summary>
    /// <returns>True if an exploit attempt was made.</returns>
    private bool TryStackSmash(string softwareVersion)
    {
        var foundExploit = _stackExploits.TryGetValue(softwareVersion, out var exploit);
        if (!foundExploit)
        {
            return false;
        }

        Log.WriteLine("Attempting stack exploit...");

        var stack = new List<byte>();

        // Search the stack backwards for the desired value
        const int readSize = 0x10;
        for (uint baseAddress = 0x01F0; baseAddress >= 0x0100; baseAddress -= readSize)
        {
            var bytes = CustomReadMemory(address: baseAddress, count: readSize);
            Log.WriteLine($"Received: {Utils.DumpBytes(bytes)}");
            if (bytes.Count != readSize)
            {
                Log.WriteLine($"Error: Expected {readSize} bytes but read {bytes.Count}.");
                return false;
            }

            stack.InsertRange(0, bytes);

            var ix = Utils.FindLastIndexOf(stack, exploit.search);
            if (ix is not null)
            {
                var address = baseAddress + ix;

                if (address + exploit.replace.Length > 0x200)
                {
                    Log.WriteLine($"Error: Stack exploit would overflow the stack.");
                    return false;
                }

                Log.WriteLine("Sending Custom \"Write RAM\" block");

                var bytesToWrite = new List<byte>(
                [
                    0x87, // Write RAM
                    (byte)exploit.replace.Length,
                    (byte)(address & 0xFF),
                    (byte)((address >> 8) & 0xFF)
                ]);
                bytesToWrite.AddRange(exploit.replace);

                SendCustom(bytesToWrite);

                return true;
            }
        }

        return false; // Didn't find desired sequence on the stack
    }

    public string DumpEeprom(
        uint? address, uint? length, string? dumpFileName, byte? maxReadLength)
    {
        address ??= 0;
        length ??= 0x800;
        dumpFileName ??= $"VDO_0x{address:X4}_eeprom.bin";
        maxReadLength ??= 16;

        Utils.WriteDump(
            (addr, len) => _kwp1281.ReadEeprom((ushort)addr, len),
            (ushort)address, (ushort)length, maxReadLength.Value, dumpFileName);

        return dumpFileName;
    }

    /// <summary>
    /// http://www.maltchev.com/kiti/VAG_guide.txt
    /// </summary>
    public Dictionary<int, Block> CustomReadSoftwareVersion()
    {
        var versionBlocks = new Dictionary<int, Block>();

        Log.WriteLine("Sending Custom \"Read Software Version\" blocks");

        // The cluster can return 4 variations of software version, specified by the 2nd byte
        // of the block:
        // 0x00 - Cluster software version
        // 0x01 - Unknown
        // 0x02 - Unknown
        // 0x03 - Unknown
        for (byte variation = 0x00; variation < 0x04; variation++)
        {
            var blocks = SendCustom([0x84, variation]);
            foreach (var block in blocks.Where(b => !b.IsAckNak))
            {
                if (variation is 0x00 or 0x03)
                {
                    Log.WriteLine($"{variation:X2}: {DumpMixedContent(block)}");
                }
                else if (variation is 0x02)
                {
                    var romDate = DecodeRomBuildDate(block.Body);
                    if (romDate is not null)
                    {
                        Log.WriteLine($"{variation:X2}: {romDate}");
                    }
                    else
                    {
                        Log.WriteLine($"{variation:X2}: {DumpBinaryContent(block)}");
                    }
                }
                else
                {
                    Log.WriteLine($"{variation:X2}: {DumpBinaryContent(block)}");
                }
                versionBlocks[variation] = block;
            }
        }

        return versionBlocks;
    }

    /// <summary>
    /// Decodes the six-byte payload returned by custom command $84 $02.
    /// Layout: DD MM YY HH MM SS (binary values; YY is years since 2000).
    /// Example: 13 0B 08 0A 35 16 -> "2008-11-19 10:53:22".
    /// Returns null if the payload is missing or not a valid timestamp.
    /// </summary>
    private static string? DecodeRomBuildDate(IReadOnlyList<byte>? body)
    {
        if (body is null || body.Count != 6)
        {
            return null;
        }

        var day = body[0];
        var month = body[1];
        var year = 2000 + body[2];
        var hour = body[3];
        var minute = body[4];
        var second = body[5];

        if (month is < 1 or > 12 ||
            day < 1 || day > DateTime.DaysInMonth(year, month) ||
            hour > 23 || minute > 59 || second > 59)
        {
            return null;
        }

        var timestamp = new DateTime(
            year, month, day, hour, minute, second, DateTimeKind.Unspecified);

        return timestamp.ToString(
            "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }

    public void Reset()
    {
        Log.WriteLine("Sending Custom Reset block");
        SendCustom([0x82]);
    }

    public List<byte> CustomReadMemory(uint address, byte count)
    {
        Log.WriteLine($"Sending Custom \"Read Memory\" block (Address: ${address:X6}, Count: ${count:X2})");
        var blocks = SendCustom(
        [
            0x86,
            count,
            (byte)(address & 0xFF),
            (byte)((address >> 8) & 0xFF),
            (byte)((address >> 16) & 0xFF),
        ]);
        blocks = [.. blocks.Where(b => !b.IsAckNak)];
        if (blocks.Count != 1)
        {
            // Permissions issue?
            return [];
        }
        return [.. blocks[0].Body];
    }

    /// <summary>
    /// Write 1..16 bytes to the cluster's 16-bit address space with custom command 0x87.
    /// The handler uses only the low 16 bits of the address and checks $3C bit 0; send the
    /// $9D unlock (or call <see cref="Unlock"/>) before writing if the cluster is protected.
    /// </summary>
    public void CustomWriteMemory(ushort address, IReadOnlyList<byte> data)
    {
        if (data.Count is < 1 or > 16)
        {
            throw new ArgumentOutOfRangeException(
                nameof(data), "Custom write length must be 1..16 bytes.");
        }

        Log.WriteLine(
            $"Sending Custom \"Write RAM\" block (Address: ${address:X4}, Count: {data.Count:X2})");

        var body = new List<byte>
        {
            0x87,
            (byte)data.Count,
            (byte)(address & 0xFF),
            (byte)(address >> 8),
        };
        body.AddRange(data);

        var blocks = SendCustom(body);
        if (blocks.Count == 0 || blocks.Any(b => b.IsNak))
        {
            throw new InvalidOperationException(
                $"Custom \"Write RAM\" at ${address:X4} was NAK'd. " +
                "The cluster may be write-protected (custom $9D unlock).");
        }
    }

    /// <summary>
    /// Read the low 64KB of the cluster's NEC controller ROM.
    /// For MFA clusters, that should cover the entire ROM.
    /// For FIS clusters, the ROM is 128KB and more work is needed to retrieve the high 64KB.
    /// </summary>
    /// <param name="address"></param>
    /// <param name="count"></param>
    /// <returns></returns>
    public List<byte> CustomReadNecRom(ushort address, byte count)
    {
        Log.WriteLine($"Sending Custom \"Read NEC ROM\" block (Address: ${address:X4}, Count: ${count:X2})");
        var blocks = SendCustom(
        [
            0xA6,
            count,
            (byte)(address & 0xFF),
            (byte)((address >> 8) & 0xFF),
        ]);
        blocks = [.. blocks.Where(b => !b.IsAckNak)];
        if (blocks.Count != 1)
        {
            var titles = string.Join(", ", blocks.Select(b => $"${b.Title:X2}"));
            throw new InvalidOperationException(
                $"Custom \"Read NEC ROM\" returned {blocks.Count} blocks instead of 1" +
                (titles.Length > 0 ? $" (titles: {titles})" : " (ACK/NAK only)"));
        }
        return [.. blocks[0].Body];
    }

    /// <summary>
    /// Write bytes to the NEC's 16-bit data space with custom command 0xA7. The display
    /// firmware requires len == frameCount - 4 and takes the payload from the frame body,
    /// which is what SendCustom produces for [0xA7, len, lo, hi, data...]. The main CPU
    /// additionally caps the forwarded body at 17 bytes, so len must be &lt;= 13.
    /// </summary>
    public void CustomWriteNecRam(ushort address, IReadOnlyList<byte> data)
    {
        if (data.Count == 0 || data.Count > 13)
        {
            throw new ArgumentOutOfRangeException(
                nameof(data), "NEC write length must be 1..13 bytes (main-CPU forwarder limit).");
        }

        Log.WriteLine($"Sending Custom \"Write NEC RAM\" block (Address: ${address:X4}, Count: ${data.Count:X2})");

        var body = new List<byte>
        {
            0xA7,
            (byte)data.Count,
            (byte)(address & 0xFF),
            (byte)((address >> 8) & 0xFF),
        };
        body.AddRange(data);

        // $A7 is a deferred NEC request; a NAK usually means the previous reply is still
        // pending. Retrying is safe because the write is idempotent.
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var blocks = SendCustom(body);
            foreach (var block in blocks)
            {
                Log.WriteLine($"  reply ${block.Title:X2}: {Utils.DumpBytes(block.Body)}");
            }

            if (!blocks.Any(b => b.IsNak))
            {
                return;
            }

            Log.WriteLine(
                $"Write at ${address:X4} NAK'd (attempt {attempt}/3); retrying...");
            System.Threading.Thread.Sleep(500);
        }

        throw new InvalidOperationException(
            $"Custom \"Write NEC RAM\" was NAK'd (Address: ${address:X4})");
    }

    public List<byte> MapEeprom()
    {
        // Unlock partial EEPROM read
        Unlock();

        var map = new List<byte>();
        const byte blockSize = 1;
        for (ushort addr = 0; addr < 2048; addr += blockSize)
        {
            var blockBytes = _kwp1281.ReadEeprom(addr, blockSize);
            blockBytes =
            [
                .. Enumerable.Repeat(blockBytes == null ? (byte)0 : (byte)0xFF, blockSize)
            ];
            map.AddRange(blockBytes);
        }

        return map;
    }

    public void DumpMem(string dumpFileName, uint startAddress, uint length)
    {
        Utils.WriteDump(
            (addr, len) => CustomReadMemory(addr, len),
            startAddress, length,
            maxReadLength: 15,
            dumpFileName);
    }

    private List<Block> SendCustom(List<byte> blockCustomBytes)
    {
        if (blockCustomBytes[0] > 0x80 && !_additionalCustomCommandsUnlocked)
        {
            CustomUnlockAdditionalCommands();
            _additionalCustomCommandsUnlocked = true;
        }

        blockCustomBytes.Insert(0, (byte)BlockTitle.Custom);
        _kwp1281.SendBlock(blockCustomBytes);
        return _kwp1281.ReceiveBlocks();
    }

    public (bool succeeded, string softwareVersion) Unlock()
    {
        var versionBlocks = CustomReadSoftwareVersion();
        if (versionBlocks.Count == 0)
        {
            Log.WriteLine("Cluster did not return software version.");
            return (succeeded: false, softwareVersion: "");
        }

        // Now we need to send an unlock code that is unique to each ROM version
        Log.WriteLine("Sending Custom \"Unlock partial EEPROM read\" block");
        var softwareVersion = SoftwareVersionToString(versionBlocks[0].Body);
        var unlockCodes = GetClusterUnlockCodes(softwareVersion);
        var unlocked = false;
        foreach (var unlockCode in unlockCodes)
        {
            var unlockCommand = new List<byte> { 0x9D };
            unlockCommand.AddRange(unlockCode);
            var unlockResponse = SendCustom(unlockCommand);
            if (unlockResponse.Count != 1)
            {
                throw new InvalidOperationException(
                    $"Received multiple responses from unlock request.");
            }
            if (unlockResponse[0].IsAck)
            {
                Log.WriteLine(
                    $"Unlock code for software version '{softwareVersion}' is{Utils.Dump(unlockCode)}");
                if (unlockCodes.Count > 1)
                {
                    Log.WriteLine("Please report this to the program author.");
                }
                unlocked = true;
                break;
            }
            else if (!unlockResponse[0].IsNak)
            {
                throw new InvalidOperationException(
                    $"Received non-ACK/NAK ${unlockResponse[0].Title:X2} from unlock request.");
            }
        }
        return (unlocked, softwareVersion);
    }

    private const int MaxAccessLevel = 7;

    /// <summary>
    /// Tries to perform seed/key authentication with cluster.
    /// </summary>
    public void SeedKeyAuthenticate()
    {
        // Perform Seed/Key authentication
        Log.WriteLine("Sending Custom \"Seed request\" block");
        var response = SendCustom([0x96, 0x01]);

        var responseBlocks = response.Where(b => !b.IsAckNak).ToList();
        if (responseBlocks is [CustomBlock customBlock])
        {
            Log.WriteLine($"Block: {Utils.Dump(customBlock.Body)}");

            var keyBytes = VdoKeyFinder.FindKey(
                [.. customBlock.Body], MaxAccessLevel);

            Log.WriteLine("Sending Custom \"Key response\" block");

            var keyResponse = new List<byte> { 0x96, 0x02 };
            keyResponse.AddRange(keyBytes);

            _ = SendCustom(keyResponse);
        }
    }

    /// <summary>
    /// Returns true when the cluster exposes the custom $96 seed/key mechanism and has not
    /// already reached the maximum access level. A NAK to the access-level request means the
    /// command is not implemented (as on V599LLA-lineage clusters), so no seed/key is required.
    /// An unknown/empty response is treated the same way; the subsequent EEPROM or memory
    /// operation still fails cleanly if the cluster is actually protected.
    /// </summary>
    public bool RequiresSeedKey()
    {
        var accessLevel = GetAccessLevel(out bool notImplemented);
        if (notImplemented)
        {
            Log.WriteLine(
                "Cluster does not implement the access-level request (custom $96); " +
                "treating it as no Seed/Key required.");
            return false;
        }

        if (accessLevel is null)
        {
            Log.WriteLine(
                "Access level is unknown; treating it as no Seed/Key required.");
            return false;
        }

        return accessLevel != MaxAccessLevel;
    }

    private int? GetAccessLevel(out bool notImplemented)
    {
        notImplemented = false;
        Log.WriteLine("Sending Custom \"Get Access Level\" block");
        var response = SendCustom([0x96, 0x04]);
        var responseBlocks = response.Where(b => !b.IsAckNak).ToList();
        if (responseBlocks.Count == 1 &&
            responseBlocks[0] is CustomBlock block &&
            block.Body.Count > 0)
        {
            int accessLevel = block.Body[0];
            Log.WriteLine($"Access level is {accessLevel}.");

            return accessLevel;
        }

        if (response.Any(b => b.IsNak))
        {
            notImplemented = true;
            Log.WriteLine("Custom \"Get Access Level\" was NAK'd.");
            return null;
        }

        Log.WriteLine("Access level is unknown.");
        return null;
    }

    /// <summary>
    /// Given a VDO cluster EEPROM dump, attempt to determine the SKC and return it if found.
    /// </summary>
    /// <param name="bytes">A portion of a VDO cluster EEPROM dump.</param>
    /// <param name="startAddress">The start address of bytes within the EEPROM.</param>
    /// <returns>The SKC or null if the SKC could not be determined.</returns>
    public static ushort? GetSkc(byte[] bytes, int startAddress)
    {
        string text = Encoding.ASCII.GetString(bytes);

        // There are several EEPROM formats. We can determine the format by locating the
        // 14-character immobilizer ID and noting its offset in the dump.

        var immoMatch = Regex.Match(
            text,
            @"[A-Z]{2}Z\dZ0[A-Z]\d{7}");
        if (!immoMatch.Success)
        {
            Log.WriteLine("GetSkc: Unable to find Immobilizer ID in cluster dump.");
            return null;
        }

        ushort skc;
        var index = immoMatch.Index + startAddress;

        switch (index)
        {
            case 0x090:
            case 0x0AC:
                // Immo2
                skc = Utils.GetBcd(bytes, 0x0BA - startAddress);
                return skc;
            case 0x0A2:
                // VWK501
                skc = Utils.GetShort(bytes, 0x0CC - startAddress);
                return skc;
            case 0x0E0:
                // VWK503
                skc = Utils.GetShort(bytes, 0x10A - startAddress);
                return skc;
            default:
                Log.WriteLine(
                    $"GetSkc: Unknown EEPROM (Immobilizer offset: 0x{immoMatch.Index:X3})");
                return null;
        }
    }

    /// <summary>
    /// http://www.maltchev.com/kiti/VAG_guide.txt
    /// This unlocks additional custom commands $81-$AF
    /// </summary>
    private void CustomUnlockAdditionalCommands()
    {
        Log.WriteLine("Sending Custom \"Unlock Additional Commands\" block");
        SendCustom([0x80, 0x01, 0x02, 0x03, 0x04]);
    }

    /// <summary>
    /// Different cluster models have different unlock codes. Return the appropriate one based
    /// on the cluster's software version.
    /// </summary>
    internal static List<byte[]> GetClusterUnlockCodes(string softwareVersion)
    {
        switch(softwareVersion)
        {
            case "VT5P07MH 09.00": // 7H5920872L VDO V03
                return [[0x00, 0x07, 0x43, 0x35]];

            case "VAT500LL 01.00":
            case "VAT500LL 01.20": // 1J0920905L V01
            case "VAT500MH 01.10": // 1J0920925D V06
            case "VAT500MH 01.20": // 1J5920925C V09
                return [[0x01, 0x04, 0x3D, 0x35]];

            case "$01 $00 $14 $01": // 1J0919860B V15
                return [[0x01, 0x08, 0x05, 0x02]];

            case "V798MLA 01.00": // 7D0920800F V01, 1J0919951C V55
                return [[0x02, 0x03, 0x05, 0x09]];

            case "$00 $00 $13 $01": // 8D0919880M D02
            case "$00 $00 C $01":   // 8D0919861H D15
                return [[0x09, 0x06, 0x05, 0x02]];

            case "VSQX01LM 01.00": // 6Q0920800 V11
                return [[0x31, 0x39, 0x34, 0x46]];

            case "VCLM09MH 09.00": // 3BD920848E V03
                return [[0x32, 0x31, 0x36, 0x31]];

            case "VCB07LL  09.00": // 1JD920826E V01
                return [[0x33, 0x34, 0x46, 0x4A]];

            case "VKQ501HH 09.00":
            case "VQMJ07HH 08.40": // 6Y0920843L V04
            case "VQMJ07LM 08.40": // 6Q0920923Q V02
            case "VQMJ07LM 09.00": // 6Q0920804Q V06
                return [[0x34, 0x3F, 0x43, 0x39]];

            case "VQMJ06LM 09.00": // 6Q0920903 V02
                return [[0x35, 0x3D, 0x47, 0x3E]];

            case "SS5501LM 00.80":
            case "SS5501ML 00.80":
                return [[0x36, 0x3B, 0x36, 0x3D]];

            case "VWK501LL 00.88": // 1J0920906L V58
            case "VWK501MH 00.88":
            case "VWK501LL 01.00":
            case "VWK501MH 01.00":
                return [[0x36, 0x3D, 0x3E, 0x47]];

            case "VT5X02LL 09.40":
                return [[0x36, 0x3F, 0x45, 0x42]];

            case "VQMJ09HH 05.10": // 6QE920827C V06
                return [[0x37, 0x42, 0x47, 0x43]];

            case "VWK502MH 09.00":
                return [[0x38, 0x37, 0x3E, 0x31]];

            case "VT5X02LL 09.00":
                return [[0x38, 0x39, 0x3A, 0x47]];

            case "S599CAA  01.00": // 1M0920800C V15
            case "V599HLA  00.91": // 7D0920841A V18
            case "V599HLA  01.00": // 3B0920842 B5-KOMBIINSTR. VDO V25
            case "V599LLA  00.91": // 7D0920801B V18
            case "V599LLA  01.00": // 1J0920800L V59
            case "V599LLA  03.00": // 1J0920900J V60
            case "V599MLA  01.00": // 7D0920821D V22
            case "V599MLA  03.00": // 3B0920920B V26
                return [[0x38, 0x3F, 0x40, 0x35]];

            case "MPV300LL 04.00":
            case "MPV501MH 01.00": // 7M3920820H V57
                return [[0x38, 0x47, 0x34, 0x3A]];

            case "VWK501MH 00.92": // 3B0920827C V06
            case "VWK501MH 01.10":
                return [[0x39, 0x34, 0x34, 0x40]];

            case "VBK700LL 00.96":
            case "VBK700LL 01.00":
            case "VBKX00MH 01.00":
                return [[0x3A, 0x39, 0x31, 0x43]];

            case "MPV300LL 02.00":
                return [[0x3B, 0x47, 0x03, 0x02]];

            case "SS5501LM 01.00": // 1M0920802D V05
            case "SS5501ML 01.00":
                return [[0x3C, 0x34, 0x47, 0x35]];

            case "VSQX01LM 01.20":
                return [[0x3D, 0x36, 0x40, 0x36]];

            case "S599CAA  00.80":
                return [[0x3D, 0x39, 0x3B, 0x35]];

            case "KB5M07HH 08.10": // 3U0920842B V04
            case "KB5M07HH 09.00": // 3U0920842B V06
            case "VWK503LL 09.00":
            case "VWK503MH 09.00": // 1J0920927 V02
                return [[0x3E, 0x35, 0x3D, 0x3A]];

            case "VMMJ08MH 09.00": // 1J5920826L V75
                return [[0x3E, 0x47, 0x3D, 0x48]];

            case "MPV300LL 00.90":
            case "MPV500LL 00.90":
                return [[0x3F, 0x38, 0x43, 0x38]];

            case "SS5500LM 01.00":
                return [[0x40, 0x39, 0x39, 0x38]];

            case "VSQX01LM 01.10": // 6Q0920900 V18
                return [[0x43, 0x43, 0x3D, 0x37]];

            case "MPV300LL 03.00":
                return [[0x43, 0x43, 0x43, 0x39]];

            case "KPQMLA` $01": // 6Y1920860G V12 (KPQMLA 01.60)
                return [[0x47, 0x3B, 0x31, 0x3F]];

            case "K5MJ07HH 09.00": // 5J0920840B V92
            case "K5MJ07LM 08.10": // 5J0920810C V2721446
            case "K5MJ07LM 09.00": // 5J0920900B V2823466
                return [[0x47, 0x3F, 0x39, 0x44]];

            default:
                return ClusterUnlockCodes;
        }
    }

    /// <summary>
    /// Exact 20-byte platform strings returned by custom command $84 $03, mapped to every
    /// distinct $9D unlock code observed for that exact string in the ROM dumps. Entries are
    /// ordered/grouped by the unlock code value.
    /// </summary>
    private static readonly Dictionary<string, byte[][]> FamilyUnlockCodes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["VW/T5 LL M07+ Maske "] = [[0x00, 0x07, 0x43, 0x35]], // VT5P07LL 09.00

            ["PQ24_2 LM Serie     "] = [[0x31, 0x39, 0x34, 0x46]], // VSQX01LM 01.00

            ["B5-Lingyu-MH Maske  "] = [[0x32, 0x31, 0x36, 0x31]], // VCLM09MH 09.00

            ["China Bora 07 Maske "] = [[0x33, 0x34, 0x46, 0x4A]], // VCB07LL 09.00

            ["PQ24_7 HL Flash     "] = [[0x34, 0x3F, 0x43, 0x39]], // VQMJ07HH 08.40
            ["PQ24_7 LM CDVZ Flash"] = [[0x34, 0x3F, 0x43, 0x39]], // VQMJ07LM 08.40
            ["PQ24_7 LM CDVZ Maske"] = [[0x34, 0x3F, 0x43, 0x39]], // VQMJ07LM 09.00

            ["PQ24_6 LM Serie     "] = [[0x35, 0x3D, 0x47, 0x3E]], // VQMJ06LM 09.00

            ["VW/Sk MH Serie/Flash"] = [[0x36, 0x3D, 0x3E, 0x47],  // VWK501MH 00.88
                                        [0x39, 0x34, 0x34, 0x40]], // VWK501MH 00.92 / 01.10
            ["VW/Sk MH Serie/Maske"] = [[0x36, 0x3D, 0x3E, 0x47]], // VWK501MH 01.00

            ["VW/Sk MH Maske-Serie"] = [[0x38, 0x37, 0x3E, 0x31]], // VWK502MH 09.00

            ["B5/A+ ML/HL Serie M."] = [[0x3A, 0x39, 0x31, 0x43]], // VBKX00MH 01.00

            ["VW/T5 LL M07 ROM    "] = [[0x3B, 0x3A, 0x37, 0x3E]], // VT5M07LL 09.00

            ["Skoda Superb MJ07   "] = [[0x3E, 0x35, 0x3D, 0x3A]], // KB5M07HH 08.10 / 09.00
            ["VW/Sk LL ROM-Maske  "] = [[0x3E, 0x35, 0x3D, 0x3A]], // VWK503LL 09.00
            ["VW/Sk MH ROM-Maske  "] = [[0x3E, 0x35, 0x3D, 0x3A]], // VWK503MH 09.00

            ["A4 Mex ML Masken SW "] = [[0x3E, 0x47, 0x3D, 0x48]], // VMMJ08MH 09.00

            ["PQ24_2 LM KW18/02   "] = [[0x43, 0x43, 0x3D, 0x37]], // VSQX01LM 01.10

            ["SK25 HL Serie Maske "] = [[0x47, 0x3F, 0x39, 0x44]], // K5MJ07HH 09.00
            ["SK25 LM Serie Flash2"] = [[0x47, 0x3F, 0x39, 0x44]], // K5MJ07LM 08.10
        };

    internal static string SoftwareVersionToString(List<byte> versionBytes)
    {
        if (versionBytes.Count < 9 || versionBytes.Count > 10)
        {
            return Utils.DumpMixedContent(versionBytes);
        }

        var asciiPart = Encoding.ASCII.GetString(versionBytes.ToArray()[0..^2]);
        return $"{asciiPart} {versionBytes[^1]:X2}.{versionBytes[^2]:X2}";
    }

    internal static readonly List<byte[]> ClusterUnlockCodes =
    [
        [0x00, 0x00, 0x00, 0x00],
        [0x00, 0x00, 0x03, 0x02],
        [0x00, 0x01, 0x03, 0x02],
        [0x00, 0x02, 0x03, 0x02],
        [0x00, 0x02, 0x09, 0x07],
        [0x00, 0x03, 0x03, 0x02],
        [0x00, 0x03, 0x04, 0x02],
        [0x00, 0x04, 0x03, 0x02],
        [0x00, 0x04, 0x06, 0x07],
        [0x00, 0x05, 0x03, 0x02],
        [0x00, 0x06, 0x03, 0x02],
        [0x00, 0x07, 0x02, 0x04],
        [0x00, 0x07, 0x03, 0x08],
        [0x00, 0x07, 0x43, 0x35],
        [0x00, 0x08, 0x02, 0x04],
        [0x01, 0x00, 0x03, 0x02],
        [0x01, 0x00, 0x09, 0x05],
        [0x01, 0x01, 0x00, 0x04],
        [0x01, 0x01, 0x00, 0x05],
        [0x01, 0x01, 0x00, 0x06],
        [0x01, 0x01, 0x00, 0x07],
        [0x01, 0x01, 0x00, 0x08],
        [0x01, 0x01, 0x00, 0x09],
        [0x01, 0x01, 0x01, 0x00],
        [0x01, 0x01, 0x01, 0x01],
        [0x01, 0x01, 0x01, 0x02],
        [0x01, 0x01, 0x01, 0x03],
        [0x01, 0x01, 0x01, 0x04],
        [0x01, 0x01, 0x01, 0x05],
        [0x01, 0x01, 0x01, 0x06],
        [0x01, 0x01, 0x03, 0x02],
        [0x01, 0x01, 0x03, 0x07],
        [0x01, 0x01, 0x05, 0x08],
        [0x01, 0x01, 0x07, 0x09],
        [0x01, 0x02, 0x03, 0x02],
        [0x01, 0x03, 0x03, 0x02],
        [0x01, 0x04, 0x02, 0x02],
        [0x01, 0x04, 0x03, 0x02],
        [0x01, 0x04, 0x3D, 0x35],
        [0x01, 0x05, 0x03, 0x02],
        [0x01, 0x05, 0x06, 0x08],
        [0x01, 0x05, 0x3D, 0x35],
        [0x01, 0x06, 0x00, 0x02],
        [0x01, 0x06, 0x02, 0x00],
        [0x01, 0x06, 0x03, 0x02],
        [0x01, 0x06, 0x04, 0x02],
        [0x01, 0x07, 0x00, 0x03],
        [0x01, 0x08, 0x02, 0x05],
        [0x01, 0x08, 0x03, 0x00],
        [0x01, 0x08, 0x05, 0x02],
        [0x02, 0x00, 0x03, 0x02],
        [0x02, 0x00, 0x06, 0x01],
        [0x02, 0x01, 0x03, 0x02],
        [0x02, 0x02, 0x03, 0x02],
        [0x02, 0x02, 0x04, 0x01],
        [0x02, 0x02, 0x09, 0x02],
        [0x02, 0x03, 0x03, 0x02],
        [0x02, 0x03, 0x05, 0x09],
        [0x02, 0x04, 0x00, 0x02],
        [0x02, 0x04, 0x03, 0x02],
        [0x02, 0x05, 0x00, 0x02],
        [0x02, 0x05, 0x03, 0x02],
        [0x02, 0x05, 0x06, 0x09],
        [0x02, 0x05, 0x08, 0x01],
        [0x02, 0x06, 0x03, 0x02],
        [0x02, 0x06, 0x06, 0x09],
        [0x02, 0x09, 0x02, 0x06],
        [0x02, 0x09, 0x04, 0x02],
        [0x02, 0x09, 0x04, 0x03],
        [0x02, 0x32, 0x3B, 0x37],
        [0x03, 0x00, 0x03, 0x02],
        [0x03, 0x00, 0x03, 0x07],
        [0x03, 0x00, 0x07, 0x01],
        [0x03, 0x01, 0x03, 0x02],
        [0x03, 0x02, 0x03, 0x02],
        [0x03, 0x02, 0x05, 0x02],
        [0x03, 0x03, 0x03, 0x02],
        [0x03, 0x03, 0x08, 0x04],
        [0x03, 0x03, 0x09, 0x03],
        [0x03, 0x04, 0x03, 0x02],
        [0x03, 0x05, 0x03, 0x02],
        [0x03, 0x06, 0x03, 0x02],
        [0x03, 0x08, 0x02, 0x05],
        [0x04, 0x00, 0x03, 0x02],
        [0x04, 0x01, 0x03, 0x02],
        [0x04, 0x01, 0x03, 0x08],
        [0x04, 0x02, 0x03, 0x02],
        [0x04, 0x02, 0x06, 0x06],
        [0x04, 0x03, 0x03, 0x02],
        [0x04, 0x04, 0x03, 0x02],
        [0x04, 0x04, 0x09, 0x04],
        [0x04, 0x05, 0x03, 0x02],
        [0x04, 0x05, 0x05, 0x02],
        [0x04, 0x06, 0x03, 0x02],
        [0x04, 0x07, 0x00, 0x07],
        [0x05, 0x00, 0x03, 0x02],
        [0x05, 0x01, 0x03, 0x02],
        [0x05, 0x01, 0x04, 0x08],
        [0x05, 0x02, 0x03, 0x02],
        [0x05, 0x02, 0x03, 0x09],
        [0x05, 0x02, 0x09, 0x02],
        [0x05, 0x03, 0x03, 0x02],
        [0x05, 0x04, 0x03, 0x02],
        [0x05, 0x05, 0x03, 0x02],
        [0x05, 0x05, 0x08, 0x09],
        [0x05, 0x05, 0x09, 0x05],
        [0x05, 0x06, 0x03, 0x02],
        [0x05, 0x08, 0x05, 0x02],
        [0x06, 0x00, 0x02, 0x02],
        [0x06, 0x00, 0x03, 0x00],
        [0x06, 0x00, 0x03, 0x02],
        [0x06, 0x01, 0x03, 0x02],
        [0x06, 0x02, 0x03, 0x02],
        [0x06, 0x03, 0x03, 0x02],
        [0x06, 0x04, 0x03, 0x02],
        [0x06, 0x04, 0x07, 0x01],
        [0x06, 0x05, 0x03, 0x02],
        [0x06, 0x06, 0x03, 0x02],
        [0x06, 0x06, 0x09, 0x06],
        [0x06, 0x09, 0x01, 0x02],
        [0x06, 0x09, 0x03, 0x09],
        [0x06, 0x09, 0x05, 0x03],
        [0x07, 0x00, 0x03, 0x02],
        [0x07, 0x00, 0x06, 0x04],
        [0x07, 0x01, 0x03, 0x02],
        [0x07, 0x02, 0x03, 0x02],
        [0x07, 0x03, 0x03, 0x02],
        [0x07, 0x03, 0x05, 0x03],
        [0x07, 0x04, 0x03, 0x02],
        [0x07, 0x05, 0x03, 0x02],
        [0x07, 0x06, 0x03, 0x02],
        [0x07, 0x07, 0x09, 0x04],
        [0x07, 0x07, 0x09, 0x07],
        [0x08, 0x00, 0x03, 0x02],
        [0x08, 0x01, 0x03, 0x02],
        [0x08, 0x01, 0x06, 0x05],
        [0x08, 0x02, 0x01, 0x04],
        [0x08, 0x02, 0x03, 0x02],
        [0x08, 0x02, 0x03, 0x05],
        [0x08, 0x03, 0x03, 0x02],
        [0x08, 0x04, 0x02, 0x02],
        [0x08, 0x04, 0x03, 0x02],
        [0x08, 0x05, 0x03, 0x02],
        [0x08, 0x06, 0x03, 0x02],
        [0x08, 0x06, 0x07, 0x06],
        [0x08, 0x08, 0x09, 0x08],
        [0x09, 0x00, 0x03, 0x02],
        [0x09, 0x01, 0x01, 0x07],
        [0x09, 0x01, 0x03, 0x02],
        [0x09, 0x02, 0x03, 0x02],
        [0x09, 0x02, 0x06, 0x06],
        [0x09, 0x03, 0x03, 0x02],
        [0x09, 0x03, 0x09, 0x06],
        [0x09, 0x04, 0x03, 0x02],
        [0x09, 0x05, 0x02, 0x03],
        [0x09, 0x05, 0x03, 0x02],
        [0x09, 0x05, 0x05, 0x08],
        [0x09, 0x06, 0x03, 0x02],
        [0x09, 0x06, 0x04, 0x09],
        [0x09, 0x06, 0x05, 0x02],
        [0x09, 0x09, 0x03, 0x02],
        [0x09, 0x09, 0x09, 0x09],
        [0x31, 0x39, 0x34, 0x46],
        [0x31, 0x44, 0x35, 0x43],
        [0x32, 0x31, 0x36, 0x31],
        [0x32, 0x37, 0x3E, 0x31],
        [0x33, 0x34, 0x46, 0x4A],
        [0x34, 0x3F, 0x43, 0x39],
        [0x35, 0x3B, 0x39, 0x3D],
        [0x35, 0x3C, 0x31, 0x3C],
        [0x35, 0x3D, 0x04, 0x01],
        [0x35, 0x3D, 0x47, 0x3E],
        [0x35, 0x40, 0x3F, 0x38],
        [0x35, 0x43, 0x31, 0x38],
        [0x35, 0x47, 0x34, 0x3C],
        [0x36, 0x3B, 0x36, 0x3D],
        [0x36, 0x3D, 0x3E, 0x47],
        [0x36, 0x3F, 0x45, 0x42],
        [0x36, 0x40, 0x36, 0x3D],
        [0x37, 0x39, 0x3C, 0x47],
        [0x37, 0x3B, 0x32, 0x02],
        [0x37, 0x3D, 0x43, 0x43],
        [0x37, 0x42, 0x47, 0x43],
        [0x38, 0x34, 0x34, 0x37],
        [0x38, 0x37, 0x3E, 0x31],
        [0x38, 0x39, 0x39, 0x40],
        [0x38, 0x39, 0x3A, 0x47],
        [0x38, 0x3F, 0x40, 0x35],
        [0x38, 0x43, 0x38, 0x3F],
        [0x38, 0x47, 0x34, 0x3A],
        [0x39, 0x34, 0x34, 0x40],
        [0x39, 0x43, 0x43, 0x43],
        [0x3A, 0x31, 0x31, 0x36],
        [0x3A, 0x34, 0x47, 0x38],
        [0x3A, 0x39, 0x31, 0x43],
        [0x3A, 0x39, 0x41, 0x43],
        [0x3A, 0x3B, 0x35, 0x3C],
        [0x3A, 0x3B, 0x35, 0x4C],
        [0x3A, 0x3D, 0x35, 0x3E],
        [0x3B, 0x33, 0x3E, 0x37],
        [0x3B, 0x3A, 0x37, 0x3E],
        [0x3B, 0x46, 0x23, 0x10],
        [0x3B, 0x46, 0x23, 0x1B],
        [0x3B, 0x46, 0x23, 0x1D],
        [0x3B, 0x47, 0x03, 0x02],
        [0x3C, 0x31, 0x3C, 0x35],
        [0x3C, 0x34, 0x47, 0x35],
        [0x3D, 0x36, 0x40, 0x36],
        [0x3D, 0x39, 0x3B, 0x35],
        [0x3E, 0x35, 0x3D, 0x3A],
        [0x3E, 0x35, 0x43, 0x30],
        [0x3E, 0x35, 0x43, 0x39],
        [0x3E, 0x35, 0x43, 0x40],
        [0x3E, 0x35, 0x43, 0x41],
        [0x3E, 0x35, 0x43, 0x42],
        [0x3E, 0x35, 0x43, 0x43],
        [0x3E, 0x35, 0x43, 0x44],
        [0x3E, 0x39, 0x31, 0x43],
        [0x3E, 0x39, 0x35, 0x40],
        [0x3E, 0x39, 0x43, 0x34],
        [0x3E, 0x3F, 0x40, 0x35],
        [0x3E, 0x47, 0x3D, 0x48],
        [0x3F, 0x31, 0x3B, 0x47],
        [0x3F, 0x38, 0x43, 0x38],
        [0x3F, 0x43, 0x35, 0x3E],
        [0x40, 0x30, 0x3E, 0x39],
        [0x40, 0x34, 0x34, 0x39],
        [0x40, 0x39, 0x39, 0x38],
        [0x40, 0x43, 0x35, 0x3E],
        [0x41, 0x43, 0x35, 0x3E],
        [0x42, 0x43, 0x35, 0x3E],
        [0x42, 0x45, 0x3F, 0x36],
        [0x43, 0x31, 0x39, 0x3A],
        [0x43, 0x43, 0x35, 0x3E],
        [0x43, 0x43, 0x3D, 0x37],
        [0x43, 0x43, 0x43, 0x39],
        [0x43, 0x45, 0x31, 0x3D],
        [0x44, 0x43, 0x35, 0x3E],
        [0x45, 0x39, 0x34, 0x43],
        [0x47, 0x3A, 0x39, 0x38],
        [0x47, 0x3B, 0x31, 0x3F],
        [0x47, 0x3C, 0x39, 0x37],
        [0x47, 0x3E, 0x3D, 0x36],
        [0x47, 0x3F, 0x39, 0x44],
    ];

    private static string DumpMixedContent(Block block)
    {
        if (block.IsNak)
        {
            return "NAK";
        }

        return Utils.DumpMixedContent(block.Body);
    }

    private static string DumpBinaryContent(Block block)
    {
        if (block.IsNak)
        {
            return "NAK";
        }

        return Utils.DumpBytes(block.Body);
    }

    public void WriteRam(ushort address, byte value)
    {
        Log.WriteLine("Sending Custom \"Write RAM\" block");

        SendCustom(
            [
                0x87,
                1, // Count
                (byte)(address & 0xFF),
                (byte)((address >> 8) & 0xFF),
                value
            ]);
    }

    public void WriteEeprom(uint? address, byte[] bytes)
    {
        address ??= 0;

        Utils.LoadDump(
            _kwp1281.WriteEeprom,
            address.Value, bytes, maxWriteLength: 16);
    }

    /// <summary>
    /// Clear a stale deferred reply in the VDO main CPU's custom-command state
    /// ($78 bit 1 / $7A). A zero-count $A6 request makes the NEC answer with a
    /// zero-data $A6 frame; the main-CPU parser rejects that frame before the
    /// 17-byte reply copy, so it cannot re-set the stale state, while the KWP
    /// handler still consumes and clears any stale reply state.
    /// </summary>
    public void ResetNecDeferredReply()
    {
        Log.WriteLine("Clearing deferred NEC reply state...");
        try
        {
            SendCustom([0xA6, 0x00, 0x00, 0x00]);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            Log.WriteLine($"NEC deferred-reply reset failed ({ex.Message}); continuing.");
        }

        // Give the main CPU's display task time to process the zero-length NEC
        // reply (rejected by the reply parser without calling the 17-byte copy).
        Thread.Sleep(400);
    }

    private readonly IKW1281Dialog _kwp1281;
    private bool _additionalCustomCommandsUnlocked;

    public VdoCluster(IKW1281Dialog kwp1281)
    {
        _kwp1281 = kwp1281;
        _additionalCustomCommandsUnlocked = false;
    }
}
