using BitFab.KW1281Test.Blocks;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Threading;

namespace BitFab.KW1281Test.Cluster;

internal class AudiC5Cluster : ICluster
{
    public static bool IsAudiC5(ControllerInfo ecuInfo)
    {
        if (ecuInfo.Text.Contains("M73"))
        {
            return false;
        }

        return
            ecuInfo.Text.Contains("4B0920") ||
            ecuInfo.Text.Contains("4Z7920") ||
            ecuInfo.Text.Contains("8D0920") ||
            ecuInfo.Text.Contains("8L0920") ||
            ecuInfo.Text.Contains("8Z0920");
    }

    public void UnlockForEepromReadWrite()
    {
        // It's questionable whether "0x1B, 0x80, 0x01, 0x02, 0x03, 0x04" is supported on any Audi
        // cluster.

        Log.WriteLine("Sending custom \"Unlock Additional Commands\" block.");
        _kw1281Dialog.SendBlock([0x1B, 0x80, 0x01, 0x02, 0x03, 0x04]);
        var unlockBlock = _kw1281Dialog.ReceiveBlock();
        if (unlockBlock is not AckBlock)
        {
            // Real VVDI2 traces show the cluster NAKing this same challenge yet the tool
            // proceeds straight to the password login anyway, so don't treat this as fatal.
            Log.WriteLine($"Warning: Expected ACK block but received: {unlockBlock}");
        }

        string[] passwords =
        [
            "loginas9",
            "n7KB2Qat",
        ];

        var succeeded = false;
        foreach (var password in passwords)
        {
            Log.WriteLine($"Sending custom login block with '{password}'.");
            var blockBytes = new List<byte>([0x1B, 0x80]); // Custom 0x80
            blockBytes.AddRange(Encoding.ASCII.GetBytes(password));
            _kw1281Dialog.SendBlock(blockBytes);

            var block = _kw1281Dialog.ReceiveBlock();
            if (block is NakBlock)
            {
                continue;
            }
            else if (block is AckBlock)
            {
                Log.WriteLine("Login succeeded.");
                succeeded = true;
                break;
            }

            throw new InvalidOperationException(
                $"Expected ACK block but received: {block}");
        }

        if (!succeeded)
        {
            throw new InvalidOperationException("Unable to login to cluster");
        }

        _kw1281Dialog.EndCommunication();

        Log.WriteLine("Switching to special Audi protocol.");

        var @interface = _kw1281Dialog.KwpCommon.Interface;
        @interface.SetBaudRate(19200);
        @interface.SetParity(Parity.Even);
        @interface.ClearReceiveBuffer();

        Thread.Sleep(TimeSpan.FromSeconds(1));

        Login();
    }

    public void DumpMem(string dumpFileName, uint startAddress, uint length)
    {
        Utils.WriteDump(
            (addr, len) => ReadMemory(addr, len),
            startAddress, length,
            maxReadLength: 21,
            dumpFileName);

        _kw1281Dialog.SetDisconnected();
    }

    public string DumpEeprom(
        uint? address, uint? length, string? dumpFileName, byte? maxReadLength)
    {
        address ??= 0;
        length ??= 0x800;
        dumpFileName ??= $"AudiC5_0x{address:X4}_eeprom.bin";
        maxReadLength ??= 20;

        Log.WriteLine($"Dumping EEPROM to {dumpFileName}");
        Utils.WriteDump(
            (addr, len) => ReadEepromByAddress(addr, len),
            (uint)address, (uint)length, maxReadLength.Value, dumpFileName);

        _kw1281Dialog.SetDisconnected();

        return dumpFileName;
    }

    /// <summary>
    /// Writes the contents of <paramref name="filename"/> to EEPROM starting at
    /// <paramref name="address"/>. Confirmed against real unlocking-tool write traffic (both a
    /// full 2048-byte image write and a small 2-byte targeted write) — same $77 opcode/framing
    /// as $72 ReadEeprom, just with the data to write appended to the request instead of the
    /// response.
    /// </summary>
    public void WriteEeprom(uint? address, string? filename)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(filename);

        var data = File.ReadAllBytes(filename);

        if (address + data.Length > 2048)
        {
            Log.WriteLine("Failed: Start address + file length must be <= 2048");
            return;
        }

        Log.WriteLine($"Writing EEPROM from {filename}");
        WriteEeprom((ushort)address.Value, data);

        ResetInternal();

        _kw1281Dialog.SetDisconnected();
    }

    public void Reset()
    {
        UnlockForEepromReadWrite();
        ResetInternal();
    }

    /// <summary>
    /// Only call this after switching to special Audi protocol via UnlockForEepromReadWrite().
    /// </summary>
    private void ResetInternal()
    {
        Log.WriteLine("Sending 'Reset' block.");
        WriteBlock([Constants.S, 0x82]);
    }

    private const int MaxAccessLevel = 8;

    private void Login()
    {
        SendHello();
        LoginWithPassword();

        var accessLevel = GetAccessLevel();
        if (accessLevel is not null && accessLevel != MaxAccessLevel)
        {
            UnlockViaSeedKey();
        }
    }

    private void SendHello()
    {
        Log.WriteLine("Sending 'Hello' block.");
        WriteBlock([Constants.Hello]);

        var blockBytes = ReadBlock();
        Log.WriteLine($"Received block:{Utils.Dump(blockBytes)}");
        if (BlockTitle(blockBytes) != Constants.Hello)
        {
            Log.WriteLine($"Warning: Expected block of type 0x{Constants.Hello:X2}");
        }
    }

    private void LoginWithPassword()
    {
        string[] passwords =
        [
            "19xDR8xS",
            "vdokombi",
            "w10kombi",
            "w10serie",
        ];

        foreach (var password in passwords)
        {
            Log.WriteLine($"Sending login request with '{password}'.");

            var blockBytes = new List<byte> { Constants.S, 0x9D };
            blockBytes.AddRange(Encoding.ASCII.GetBytes(password));
            WriteBlock(blockBytes);

            blockBytes = ReadBlock();
            Log.WriteLine($"Received block:{Utils.Dump(blockBytes)}");

            if (BlockTitle(blockBytes) == Constants.Ack)
            {
                Log.WriteLine("Succeeded");
                return;
            }

            Log.WriteLine($"Warning: Expected block of type 0x{Constants.Ack:X2}");
        }

        throw new InvalidOperationException("Unable to login to cluster");
    }

    private int? GetAccessLevel()
    {
        Log.WriteLine("Sending \"Get Access Level\" request.");
        WriteBlock([Constants.S, 0x96, 0x04]);
        var blockBytes = ReadBlock();
        Log.WriteLine($"Received block:{Utils.Dump(blockBytes)}");

        if (BlockTitle(blockBytes) == Constants.S && blockBytes.Count > 3)
        {
            int accessLevel = blockBytes[3];
            Log.WriteLine($"Access level is {accessLevel}.");
            return accessLevel;
        }

        Log.WriteLine("Warning: Access level is unknown.");
        return null;
    }

    private void UnlockViaSeedKey()
    {
        Log.WriteLine("Sending \"Seed Request\" request.");
        WriteBlock([Constants.S, 0x96, 0x01]);
        var blockBytes = ReadBlock();
        Log.WriteLine($"Received block:{Utils.Dump(blockBytes)}");

        if (BlockTitle(blockBytes) != Constants.S || blockBytes.Count != 14)
        {
            Log.WriteLine("Warning: Unexpected response to seed request. EEPROM access will likely fail.");
            return;
        }

        var seed = blockBytes.Skip(3).Take(10).ToArray();
        var key = VdoKeyFinder.FindKey(seed, MaxAccessLevel);

        Log.WriteLine("Sending \"Key Response\" request.");
        var keyBlockBytes = new List<byte> { Constants.S, 0x96, 0x02 };
        keyBlockBytes.AddRange(key);
        WriteBlock(keyBlockBytes);

        blockBytes = ReadBlock();
        Log.WriteLine($"Received block:{Utils.Dump(blockBytes)}");
        if (BlockTitle(blockBytes) != Constants.Ack)
        {
            Log.WriteLine("Warning: Key was not accepted. EEPROM access will likely fail.");
        }

        // An ACK above only confirms the block was well-formed, not that the key was actually
        // correct, so re-query to see whether access level genuinely changed.
        GetAccessLevel();
    }

    private void WriteEeprom(ushort startAddr, byte[] data)
    {
        const byte maxWriteLength = 18;

        var succeeded = true;
        for (var offset = 0; offset < data.Length; offset += maxWriteLength)
        {
            var chunkLen = (byte)Math.Min(data.Length - offset, maxWriteLength);
            var addr = (ushort)(startAddr + offset);

            List<byte> blockBytes =
            [
                Constants.WriteEeprom,
                chunkLen,
                (byte)(addr >> 8),
                (byte)(addr & 0xFF),
            ];
            blockBytes.AddRange(data.Skip(offset).Take(chunkLen));
            WriteBlock(blockBytes);

            var response = ReadBlock();
            Log.WriteLine($"Received block:{Utils.Dump(response)}");
            if (BlockTitle(response) != Constants.Ack)
            {
                succeeded = false;
                Log.WriteLine(
                    $"Warning: Expected block of type 0x{Constants.Ack:X2} but got 0x{BlockTitle(response):X2} (address 0x{addr:X4})");
            }
        }

        if (!succeeded)
        {
            Log.WriteLine();
            Log.WriteLine("**********************************************************************");
            Log.WriteLine("*** Warning: Some bytes may not have been written (see warnings above) ***");
            Log.WriteLine("**********************************************************************");
            Log.WriteLine();
        }
    }

    private List<byte> ReadEepromByAddress(uint addr, byte readLength)
    {
        List<byte> blockBytes =
        [
            Constants.ReadEeprom,
            readLength,
            (byte)(addr >> 8),
            (byte)(addr & 0xFF)
        ];
        WriteBlock(blockBytes);

        blockBytes = ReadBlock();
        Log.WriteLine($"Received block:{Utils.Dump(blockBytes)}");

        if (BlockTitle(blockBytes) != Constants.ReadEeprom)
        {
            Log.WriteLine(
                $"Warning: Expected block of type 0x{Constants.ReadEeprom:X2} but got 0x{BlockTitle(blockBytes):X2} (address 0x{addr:X4})");
            return [];
        }

        var expectedLength = readLength + 4;
        var actualLength = blockBytes.Count;
        if (blockBytes.Count != expectedLength)
        {
            Log.WriteLine(
                $"Warning: Expected block length 0x{expectedLength:X2} but length is 0x{actualLength:X2}");
        }

        return [.. blockBytes.Skip(3).Take(actualLength - 4)];
    }

    private List<byte> ReadMemory(uint address, byte count)
    {
        // We use the high bit of the segment to indicate that the secondary processor's memory
        // should be read instead of the primary.

        byte segment = (byte)((address >> 16) & 0xFF);
        byte startOfBlock = Constants.StartOfBlock; // Use primary processor

        if (segment > 0x7F)
        {
            segment &= 0x7F;
            startOfBlock = Constants.AlternateStartOfBlock; // Use secondary processor
        }

        // This delay frees up the internal UART so that FIS traffic can flow between the primary
        // and secondary processors. Otherwise, a long series of ReadMemory calls to the secondary
        // processor will fail with a timeout. It also seems to reduce occasional timeouts when
        // reading memory from the primary processor.
        Thread.Sleep(20);

        List<byte> blockBytes =
        [
            Constants.ReadMemory,
            count,
            segment,
            (byte)((address >> 8) & 0xFF),
            (byte)(address & 0xFF),
        ];

        WriteBlock(blockBytes, startOfBlock);

        blockBytes = ReadBlock(startOfBlock);

        if (blockBytes.Count == count + 4 && BlockTitle(blockBytes) == Constants.ReadMemory)
        {
            return [.. blockBytes.Skip(3).Take(count)];
        }
        else
        {
            // Return nothing so that WriteDump records the failure instead of saving
            // zeros as if they had been read.
            Log.WriteLine($"Received unexpected response '{Utils.Dump(blockBytes)}'.");
            return [];
        }
    }

    private static byte BlockTitle(IReadOnlyList<byte> blockBytes)
    {
        return blockBytes[2];
    }

    private void WriteBlock(
        IReadOnlyCollection<byte> bodyBytes,
        byte startOfBlock = Constants.StartOfBlock)
    {
        byte checksum = 0x00;
        var sentBytes = new List<byte>(bodyBytes.Count + 3);

        WriteBlockByte(startOfBlock);
        WriteBlockByte((byte)(bodyBytes.Count + 3)); // Block length
        foreach (var bodyByte in bodyBytes)
        {
            WriteBlockByte(bodyByte);
        }

        _kw1281Dialog.KwpCommon.WriteByte(checksum);
        sentBytes.Add(checksum);
        Log.WriteLine($"Sending block:{Utils.Dump(sentBytes)}.");
        return;

        void WriteBlockByte(byte b)
        {
            _kw1281Dialog.KwpCommon.WriteByte(b);
            checksum ^= b;
            sentBytes.Add(b);
        }
    }

    private List<byte> ReadBlock(
        byte startOfBlock = Constants.StartOfBlock)
    {
        var blockBytes = new List<byte>();
        byte checksum = 0x00;

        try
        {
            var header = ReadByte();
            var blockSize = ReadByte();
            for (var i = 0; i < blockSize - 2; i++)
            {
                ReadByte();
            }

            if (header != startOfBlock)
            {
                throw new InvalidOperationException(
                    $"Expected 0x{startOfBlock:X2} header byte but got 0x{header:X2}");
            }

            if (checksum != 0x00)
            {
                throw new InvalidOperationException(
                    $"Expected 0x00 block checksum but got 0x{checksum:X2}");
            }
        }
        catch (Exception ex)
        {
            Log.WriteLine($"Error reading block: {ex}");
            Log.WriteLine($"Partial block: {Utils.Dump(blockBytes)}");
            throw;
        }

        return blockBytes;

        byte ReadByte()
        {
            var b = _kw1281Dialog.KwpCommon.ReadByte();
            checksum ^= b;
            blockBytes.Add(b);
            return b;
        }
    }

    public void WriteEeprom(uint? address, byte[] bytes)
    {
        throw new NotImplementedException();
    }

    private static class Constants
    {
        public const byte Ack = 0x06;
        public const byte Nak = 0x15;
        public const byte X = 0x17;             // Special subcommands
        public const byte G = 0x47;             // 'G' - Special subcommands
        public const byte Hello = 0x49;         // 'I'
        public const byte ReadMemory = 0x52;    // 'R'
        public const byte S = 0x53;             // 'S' - Special subcommands
        public const byte WriteMemory = 0x57;   // 'W'
        public const byte ReadEeprom = 0x72;    // 'r'
        public const byte WriteEeprom = 0x77;   // 'w'
        public const byte StartOfBlock = 0xD1;
        public const byte AlternateStartOfBlock = 0xD2;
    }

    private readonly IKW1281Dialog _kw1281Dialog;

    public AudiC5Cluster(IKW1281Dialog kw1281Dialog)
    {
        _kw1281Dialog = kw1281Dialog;
    }
}
