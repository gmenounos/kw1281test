using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace BitFab.KW1281Test;

internal static class Utils
{
    public static string Dump(IEnumerable<byte> bytes)
    {
        var sb = new StringBuilder();
        foreach (var b in bytes)
        {
            sb.Append($" {b:X2}");
        }
        return sb.ToString();
    }

    // TODO: Merge with Dump()
    public static string DumpBytes(IEnumerable<byte> bytes)
    {
        var sb = new StringBuilder();
        foreach (var b in bytes)
        {
            sb.Append($"${b:X2} ");
        }
        return sb.ToString();
    }

    public static string DumpDecimal(IEnumerable<byte> bytes)
    {
        var sb = new StringBuilder();
        foreach (var b in bytes)
        {
            sb.Append($" {b:D3}");
        }
        return sb.ToString();
    }

    public static string DumpAscii(IEnumerable<byte> bytes)
    {
        var sb = new StringBuilder();
        foreach (var b in bytes)
        {
            sb.Append((char)b);
        }
        return sb.ToString();
    }

    public static string DumpMixedContent(IEnumerable<byte> content)
    {
        char mode = '?';
        var sb = new StringBuilder();
        foreach (var b in content)
        {
            if (b is >= 32 and <= 126)
            {
                if (mode == 'X')
                {
                    sb.Append(' ');
                }
                mode = 'A';

                sb.Append((char)b);
            }
            else
            {
                if (mode != '?')
                {
                    sb.Append(' ');
                }
                mode = 'X';

                sb.Append($"${b:X2}");
            }
        }
        return sb.ToString();
    }

    public static uint ParseUint(string numberString)
    {
        uint number;

        if (numberString.StartsWith('$'))
        {
            number = uint.Parse(numberString[1..], NumberStyles.HexNumber);
        }
        else if (numberString.ToLower().StartsWith("0x"))
        {
            number = uint.Parse(numberString[2..], NumberStyles.HexNumber);
        }
        else
        {
            number = uint.Parse(numberString);
        }

        return number;
    }

    /// <summary>
    /// Utils.ParseUint that returns false instead of throwing on a non-numeric token -- used to tell
    /// a numeric argument (e.g. an EEPROM START address) from a filename when scanning args.
    /// </summary>
    public static bool TryParseUint(string s, out uint value)
    {
        try
        {
            value = Utils.ParseUint(s);
            return true;
        }
        catch (FormatException)
        {
            value = 0;
            return false;
        }
        catch (OverflowException)
        {
            value = 0;
            return false;
        }
    }

    /// <summary>
    /// Little-Endian
    /// </summary>
    public static ushort GetShort(ReadOnlySpan<byte> buf, int offset)
    {
        return (ushort)(buf[offset] + buf[offset + 1] * 256);
    }

    /// <summary>
    /// Big-Endian version of GetShort
    /// </summary>
    public static ushort GetShortBE(byte[] buf, int offset)
    {
        return (ushort)(buf[offset] * 256 + buf[offset + 1]);
    }

    /// <summary>
    /// Little-Endian Binary Coded Decimal
    /// </summary>
    public static ushort GetBcd(byte[] buf, int offset)
    {
        var binary = GetShort(buf, offset);

        ushort bcd = (ushort)
            (
                (binary >> 12) * 1000 +
                ((binary >> 8) & 0x0F) * 100 +
                ((binary >> 4) & 0x0F) * 10 +
                (binary & 0x0F)
            );

        return bcd;
    }

    /// <summary>
    /// Little-Endian
    /// </summary>
    public static byte[] GetBytes(uint value)
    {
        var bytes = new byte[4];

        bytes[0] = (byte)(value & 0xFF);
        value >>= 8;
        bytes[1] = (byte)(value & 0xFF);
        value >>= 8;
        bytes[2] = (byte)(value & 0xFF);
        value >>= 8;
        bytes[3] = (byte)(value);

        return bytes;
    }

    /// <summary>
    /// Big-Endian
    /// </summary>
    public static byte[] GetBytesBE(uint value)
    {
        return
        [
            (byte)(value >> 24),
            (byte)(value >> 16),
            (byte)(value >> 8),
            (byte)value
        ];
    }

    public static byte LowByte(ushort value) =>
        (byte)(value & 0x00FF);

    public static byte HighByte(ushort value) =>
        (byte)(value >> 8);

    /// <summary>
    /// Rotate a byte right.
    /// </summary>
    public static (byte result, bool carry) RightRotate(
        byte value, bool carry)
    {
        var newCarry = (value & 0x01) != 0;
        if (carry)
        {
            return ((byte)((value >> 1) | 0x80), newCarry);
        }
        else
        {
            return ((byte)(value >> 1), newCarry);
        }
    }

    /// <summary>
    /// Left-Rotate a value.
    /// </summary>
    public static (byte result, bool carry) LeftRotate(
        byte value, bool carry)
    {
        var newCarry = (value & 0x80) != 0;
        if (carry)
        {
            return ((byte)((value << 1) | 0x01), newCarry);
        }
        else
        {
            return ((byte)(value << 1), newCarry);
        }
    }

    public static (byte result, bool carry) SubtractWithCarry(
        byte minuend, byte subtrahend, bool carry)
    {
        int result = minuend - subtrahend - (carry ? 0 : 1);
        carry = !(result < 0);

        return ((byte)result, carry);
    }

    public static byte AdjustParity(
        byte b, bool evenParity)
    {
        bool parity = !evenParity; // XORed with each bit to calculate parity bit

        for (int i = 0; i < 7; i++)
        {
            bool bit = ((b >> i) & 1) == 1;
            parity ^= bit;
        }

        if (parity)
        {
            return (byte)(b | 0x80);
        }
        else
        {
            return (byte)(b & 0x7F);
        }
    }

    public static void WriteDump(
        Func<uint, byte, List<byte>?> readBlock,
        uint startAddr,
        uint length,
        byte maxReadLength,
        string fileName)
    {
        var succeeded = true;

        // Read into a side file so that a failed or interrupted dump never replaces an
        // existing (possibly good) dump with zero-filled data.
        var partFileName = fileName + ".part";

        using (var fs = File.Create(partFileName, maxReadLength, FileOptions.WriteThrough))
        {
            for (uint addr = startAddr; addr < (startAddr + length); addr += maxReadLength)
            {
                var readLength = (byte)Math.Min(startAddr + length - addr, maxReadLength);
                var blockBytes = readBlock(addr, readLength) ?? [];
                if (blockBytes.Count < readLength)
                {
                    Log.WriteLine(
                        $"Failed to read block at address ${addr:X4} " +
                        $"(got {blockBytes.Count}/{readLength} bytes). Replacing with 0.");
                    blockBytes.AddRange(Enumerable.Repeat((byte)0, readLength - blockBytes.Count));
                    succeeded = false;
                }
                else if (blockBytes.Count > readLength)
                {
                    Log.WriteLine($"Warning: Address 0x{addr:X6}: Read {blockBytes.Count} bytes but expected {readLength}.");
                    blockBytes = blockBytes[..readLength];
                }

                fs.Write([.. blockBytes], 0, blockBytes.Count);
                fs.Flush();
            }
        }

        if (succeeded)
        {
            File.Move(partFileName, fileName, overwrite: true);
            return;
        }

        var incompleteFileName = fileName + ".incomplete";
        File.Move(partFileName, incompleteFileName, overwrite: true);

        Log.WriteLine();
        Log.WriteLine("**********************************************************************");
        Log.WriteLine("*** Warning: Some bytes could not be read and were replaced with 0 ***");
        Log.WriteLine("**********************************************************************");
        Log.WriteLine($"Incomplete dump saved to {incompleteFileName}; do not write it back.");
        Log.WriteLine($"{fileName} was not changed.");
        Log.WriteLine();

        // Stop the command: callers such as GetSkc read fileName back and must not use an
        // older dump that is still there.
        throw new UnableToProceedException();
    }

    public static void LoadDump(
        Func<ushort, List<byte>, bool> writeBlock,
        uint startAddr, byte[] bytes, uint maxWriteLength)
    {
        var succeeded = true;
        var length = bytes.Length;
        for (uint addr = startAddr; addr < (startAddr + length); addr += maxWriteLength)
        {
            var writeLength = (byte)Math.Min(startAddr + length - addr, maxWriteLength);
            if (!writeBlock(
                (ushort)addr,
                [.. bytes.Skip((int)(addr - startAddr)).Take(writeLength)]))
            {
                succeeded = false;
            }
        }

        if (!succeeded)
        {
            Log.WriteLine("Write failed. You should probably try again.");
        }
    }

    /// <summary>
    /// Returns the first line of the controller identification info.
    /// </summary>
    public static string FirstIdentLine(ControllerInfo ecuInfo)
    {
        return ecuInfo.Text.Split(Environment.NewLine).First();
    }

    public static int? FindLastIndexOf(List<byte> source, ReadOnlySpan<byte> value)
    {
        if (value.Length == 0)
        {
            return null;
        }

        var ix = CollectionsMarshal.AsSpan(source).LastIndexOf(value);
        return ix < 0 ? null : ix;
    }
}
