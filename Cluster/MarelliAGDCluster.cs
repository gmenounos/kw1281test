using BitFab.KW1281Test.CanBus;
using BitFab.KW1281Test.CANBus;
using BitFab.KW1281Test.Interface;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace BitFab.KW1281Test.Cluster;

/// <summary>
/// Used to communicate with Magneti Marelli AGD clusters such as 6L0920823 and 6Q0920804.
/// The EEPROM can only be dumped via a KWP2000 session over TP2.0 on the CAN bus.
/// </summary>
internal class MarelliAgdCluster : IDisposable
{
    public void DumpEeprom(string filename)
    {
        SecurityAccess();

        var eeprom = new List<byte>();
        byte maxRead = 0x42;

        const ushort eepromStart = 0x3000;
        const ushort eepromEnd = 0x37FF;

        Log.WriteLine("Reading EEPROM...");
        for (ushort address = eepromStart; address <= eepromEnd; address += maxRead)
        {
            var bytesToRead = Math.Min(maxRead, eepromEnd - address + 1);

            _tp20.SendPayloadWaitForAck(
                [0x23, 0x00, Utils.HighByte(address), Utils.LowByte(address), (byte)bytesToRead]);

            var kwpResponse = _tp20.GetPayloadSendAck();

            eeprom.AddRange(kwpResponse.Skip(1));
        }

        Log.WriteLine("Disconnecting...");
        _tp20.Disconnect();

        Log.WriteLine($"EEPROM read complete. Total bytes read: {eeprom.Count}");
        File.WriteAllBytes(filename, [.. eeprom]);

        var skc = eeprom[0x4EC] << 8 | eeprom[0x4ED];
        Log.WriteLine($"SKC: {skc:D5}");
    }

    public void Reboot()
    {
        SecurityAccess();

        Log.WriteLine("Sending reboot command...");
        _tp20.SendPayloadWaitForAck([0x10, 0x84]);
    }

    private void SecurityAccess()
    {
        _tp20.Open();

        Log.WriteLine("Sending Security Access request...");
        _tp20.SendPayloadWaitForAck([0x27, 0x03]);

        var payload = _tp20.GetPayloadSendAck();
        if (!payload.StartsWith(new byte[] { 0x67, 0x03 }))
        {
            throw new InvalidOperationException("Unexpected payload");
        }

        var challenge = payload.Skip(2).ToArray();
        Log.WriteLine($"Security Access challenge: {BitConverter.ToString(challenge)}");
        var response = ResponseFromChallenge(challenge);
        Log.WriteLine($"Security Access response: {BitConverter.ToString(response)}");

        Log.WriteLine("Sending Security Access response...");
        _tp20.SendPayloadWaitForAck(
            [0x27, 0x04, response[0], response[1], response[2], response[3]]);

        payload = _tp20.GetPayloadSendAck();
        if (!payload.StartsWith(new byte[] { 0x67, 0x04, 0x34 }))
        {
            throw new InvalidOperationException("Unexpected payload");
        }
    }

    private static byte[] ResponseFromChallenge(byte[] challenge)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        if (challenge.Length != 4)
        {
            throw new ArgumentException("Challenge must be 4 bytes.", nameof(challenge));
        }

        var value =
            ((uint)challenge[0] << 24)
            | ((uint)challenge[1] << 16)
            | ((uint)challenge[2] << 8)
            | challenge[3];

        for (var iteration = 0; iteration < 5; iteration++)
        {
            var highBit = (value & 0x80000000) != 0;
            value <<= 1;
            if (highBit)
            {
                value++;
                value ^= 0x13092012;
            }
        }

        return Utils.GetBytesBE(value);
    }

    const byte TesterLogicalAddress = 0x0F;
    const byte ClusterLogicalAddress = 0x07;
    const ushort TxId = 0x7AF; // CAN id that tester should transmit
    const ushort RxId = 0x7A7; // CAN id that tester should listen for

    // Channel parameters
    const byte BlockSize = 0x0F;
    const byte T1 = (0x2 << 6) | 47; // 0xAF (10 ms * 47 = 470 ms)
    const byte T2 = (0x2 << 6) | 45; // 0xAD (10 ms * 45 = 450 ms)
    const byte T3 = (0x1 << 6) | 5;  // 0x45 (1 ms * 5 = 5 ms)
    const byte T4 = (0x3 << 6) | 10; // 0xCA (100 ms * 10 = 1 s)

    private readonly ITP20 _tp20;

    public MarelliAgdCluster(IInterface @interface, bool verbose)
    {
        var canInterface = new SlCanInterface(
            @interface,
            listenIds: [0x200+ ClusterLogicalAddress, 0x200 + TesterLogicalAddress, RxId, TxId],
            verbose: verbose);
        _tp20 = new TP20(
            canInterface,
            TesterLogicalAddress,
            ClusterLogicalAddress,
            TxId,
            RxId,
            [BlockSize, T1, T2, T3, T4]);
    }

    private bool _isDisposed;

    protected virtual void Dispose(bool disposing)
    {
        if (!_isDisposed)
        {
            if (disposing)
            {
                _tp20.Dispose();
                // TODO: dispose managed state (managed objects)
            }

            // TODO: free unmanaged resources (unmanaged objects) and override finalizer
            // TODO: set large fields to null
            _isDisposed = true;
        }
    }

    // // TODO: override finalizer only if 'Dispose(bool disposing)' has code to free unmanaged resources
    // ~MarelliAgdCluster()
    // {
    //     // Do not change this code. Put cleanup code in 'Dispose(bool disposing)' method
    //     Dispose(disposing: false);
    // }

    public void Dispose()
    {
        // Do not change this code. Put cleanup code in 'Dispose(bool disposing)' method
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }
}
