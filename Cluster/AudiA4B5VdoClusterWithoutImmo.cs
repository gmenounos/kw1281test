using BitFab.KW1281Test.Blocks;
using System;
using System.Collections.Generic;
using System.Text;

namespace BitFab.KW1281Test.Cluster;

/// <summary>
/// e.g.
/// 8D0919033C  
/// B5-KOMBIINSTRUMENT D08       
/// Codierung: 00083
/// Werkstatt - Code: 000001
///
/// This class represents a VDO instrument cluster without an immobilizer,
/// as used in early Audi A4 B5 model years (approximately up to 1997).
///
/// These clusters can be identified by the fact that no indicator lights
/// in the instrument cluster turn on when only the ignition is switched on.
///
/// This implementation targets the standard (small display) variant.
/// It should work similarly with the large display variant, however
/// clusters with a large display are very rare in the early production
/// years of the Audi A4, and no hardware was available for testing.
///
/// Note about identification:
/// The label "B5-KOMBI..." (with a hyphen '-') is a good identification marker for VDO cluster.
///
/// There are instrument clusters with the exact same spare part number manufactured by UK-NSI.
/// These clusters use an underscore '_' instead of a hyphen and are labeled as "B5_KOMBI...".
///
/// Despite identical part numbers, VDO and UK-NSI clusters differ internally and
/// must be handled differently. This is only for VDO
/// </summary>
internal class AudiA4B5VdoClusterWithoutImmo : ICluster
{
    public void UnlockForEepromReadWrite()
    {
        Log.WriteLine("Sending custom login block to switch Mode");
        _kw1281Dialog.SendBlock([0x1B, 0x00,  (byte)'M', (byte)'O', (byte)'D', (byte)'E']);
        var resultBlock = _kw1281Dialog.ReceiveBlock();
        if (resultBlock is NakBlock)
        {
            throw new InvalidOperationException(
                $"Expected ACK block but received: {resultBlock}");
        }

        string[] passwords =
        [
            "Poseidon",
            "Herkules",
            "Polyphem",
        ];

        var succeeded = false;
        foreach (var password in passwords)
        {
            Log.WriteLine("Sending custom login block");
            var blockBytes = new List<byte>([0x1B, 0x01]);
            blockBytes.AddRange(Encoding.ASCII.GetBytes(password));
            _kw1281Dialog.SendBlock(blockBytes);

            var block = _kw1281Dialog.ReceiveBlock();
            if (block is NakBlock)
            {
                continue;
            }
            else if (block is not AckBlock)
            {
                throw new InvalidOperationException(
                    $"Expected ACK block but received: {block}");
            }

            succeeded = true;
            break;
        }

        if (!succeeded)
        {
            throw new InvalidOperationException("Unable to login to cluster");
        }
    }

    /// <summary>
    /// After the instrument cluster is unlocked, two EEPROM cells are
    /// automatically modified internally.
    ///
    /// As a result, the dot of the trip odometer starts blinking.
    /// Without resetting these EEPROM cells to their original values,
    /// the blinking will not stop.
    /// </summary>
    private void ClusterFinalizer()
    {
        _kw1281Dialog.WriteEeprom(0x7A, [0x00, 0x00]);
    }

    /// <summary>
    /// ToDo: What does this do? Reset?
    /// </summary>
    private void ClusterRest()
    {
        _kw1281Dialog.SendBlock([0x1B, 0x19]);
    }

    public string DumpEeprom(
        uint? address, uint? length, string? dumpFileName, byte? maxReadLength)
    {
        address ??= 0;
        length ??= 0x80;
        dumpFileName ??= $"VDO_AudiA4B5_0x{address:X4}_eeprom.bin";
        maxReadLength ??= 8;

        Utils.WriteDump(
            (addr, len) => _kw1281Dialog.ReadEeprom((ushort)addr, len),
            (ushort)address, (ushort)length, maxReadLength.Value, dumpFileName);
        ClusterFinalizer();
        ClusterRest();

        return dumpFileName;
    }

    public void WriteEeprom(uint? address, byte[] bytes)
    {
        address ??= 0;

        Utils.LoadDump(
            _kw1281Dialog.WriteEeprom,
            (uint)address, bytes, maxWriteLength: 8);

        ClusterFinalizer();
        ClusterRest();
    }

    public void Reset()
    {
        Log.WriteLine("Sending Custom \"Unlock Additional Commands\" block");
        _ = SendCustom([0x80, 0x01, 0x02, 0x03, 0x04]);

        Log.WriteLine("Sending Custom Reset block");
        _ = SendCustom([0x82]);
    }

    private List<Block> SendCustom(List<byte> blockCustomBytes)
    {
        blockCustomBytes.Insert(0, (byte)BlockTitle.Custom);
        _kw1281Dialog.SendBlock(blockCustomBytes);
        return _kw1281Dialog.ReceiveBlocks();
    }

    private readonly IKW1281Dialog _kw1281Dialog;

    public AudiA4B5VdoClusterWithoutImmo(IKW1281Dialog kw1281Dialog)
    {
        _kw1281Dialog = kw1281Dialog;
    }
}
