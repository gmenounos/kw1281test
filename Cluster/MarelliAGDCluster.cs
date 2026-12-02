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
/// The EEPROM can only be dumped over via a KWP2000 session over TP2.0 on the CAN bus.
/// </summary>
internal class MarelliAgdCluster : IDisposable
{
    const byte TesterLogicalAddress = 0x0F;
    const byte ClusterLogicalAddress = 0x07;
    const ushort TxId = 0x7AF; // CAN id that tester should transmit
    const ushort RxId = 0x7A7; // CAN id that tester should listen for

    // Channel timing parameters
    const byte T1 = (0x2 << 6) | 47; // 0xAF (10 ms * 47 = 470 ms)
    const byte T2 = (0x2 << 6) | 45; // 0xAD (10 ms * 45 = 450 ms)
    const byte T3 = (0x1 << 6) | 5;  // 0x45 (1 ms * 5 = 5 ms)
    const byte T4 = (0x3 << 6) | 10; // 0xCA (100 ms * 10 = 1 s)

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

            WriteFrameAndWaitForAck(
                [0x10, 0x23, 0x00, HighByte(address), LowByte(address), (byte)bytesToRead]);

            var kwpResponse = TP20.GetKwp2000ResponseAndSendAck(_canInterface, RxId, TxId);

            eeprom.AddRange(kwpResponse.Skip(1));
        }

        Log.WriteLine("Disconnecting...");
        _canInterface.WriteFrame(TxId, [0xA8]);

        Log.WriteLine($"EEPROM read complete. Total bytes read: {eeprom.Count}");
        File.WriteAllBytes(filename, [.. eeprom]);

        var skc = eeprom[0x4EC] << 8 | eeprom[0x4ED];
        Log.WriteLine($"SKC: {skc:D5}");
    }

    public void Reboot()
    {
        SecurityAccess();

        Log.WriteLine("Sending reboot command...");
        _canInterface.WriteFrame(TxId, [0x10, 0x10, 0x84]);
    }

    private void SecurityAccess()
    {
        _canInterface.Open();

        Log.WriteLine("Disconnecting...");
        _canInterface.WriteFrame(TxId, [0xA8]);

        Log.WriteLine("Teaching the TP RX ID 0x7AF...");
        _canInterface.WriteFrame(
            0x200 + TesterLogicalAddress,
            [ClusterLogicalAddress, 0xC0, LowByte(TxId)]);

        Log.WriteLine("Waiting for acknowledgment...");
        _canInterface.WaitForMatchingFrame(ExactMatch(
            0x200 + ClusterLogicalAddress,
            [TesterLogicalAddress, 0xD0, LowByte(RxId)]));

        Log.WriteLine("Sending desired channel parameters...");
        _canInterface.WriteFrame(TxId, [0xA0, 0x0F, T1, T2, T3, T4]);

        Log.WriteLine("Waiting for channel parameters acknowledgment...");
        _ = WaitForMatchingFrame(PrefixMatch([0xA1]));

        Log.WriteLine("Sending Security Access request...");
        WriteFrameAndWaitForAck([0x10, 0x27, 0x03]);
        var frame = WaitForMatchingFrameAndSendAck(PrefixMatch([0x10, 0x67, 0x03]));

        var challenge = frame.Data.Skip(3).ToArray();
        Log.WriteLine($"Security Access challenge: {BitConverter.ToString(challenge)}");
        var response = ResponseFromChallenge(challenge);
        Log.WriteLine($"Security Access response: {BitConverter.ToString(response)}");

        Log.WriteLine("Sending Security Access response...");
        WriteFrameAndWaitForAck(
            [0x10, 0x27, 0x04, response[0], response[1], response[2], response[3]]);
        WaitForMatchingFrameAndSendAck(ExactMatch([0x10, 0x67, 0x04, 0x34]));
    }

    private static Predicate<byte[]> ExactMatch(byte[] data) =>
        b => b.SequenceEqual(data);

    private static Predicate<byte[]> PrefixMatch(byte[] prefix) =>
        b => b.StartsWith(prefix);

    private static Predicate<CanFrame> ExactMatch(ushort id, byte[] data) =>
        f => f.Id == id && ExactMatch(data)(f.Data);

    private static Predicate<CanFrame> PrefixMatch(ushort id, byte[] prefix) =>
        f => f.Id == id && PrefixMatch(prefix)(f.Data);

    private void WriteFrameAndWaitForAck(byte[] data)
    {
        _canInterface.WriteFrame(TxId, data);
        WaitForAck();
    }

    private CanFrame WaitForMatchingFrame(Predicate<byte[]> predicate)
    {
        return _canInterface.WaitForMatchingFrame(
            f => f.Id == RxId && predicate(f.Data));
    }

    private CanFrame WaitForMatchingFrameAndSendAck(Predicate<byte[]> predicate)
    {
        var frame = WaitForMatchingFrame(predicate);
        SendAck();
        return frame;
    }

    private void SendAck()
    {
        _canInterface.WriteFrame(TxId, [0xB1]);
    }

    private void WaitForAck()
    {
        _canInterface.WaitForMatchingFrame(ExactMatch(RxId, [0xB1]));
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

    public static byte LowByte(ushort value) =>
        (byte)(value & 0x00FF);

    public static byte HighByte(ushort value) =>
        (byte)(value >> 8);

    private readonly ISlCanInterface _canInterface;
    private bool disposedValue;

    public MarelliAgdCluster(IInterface @interface, bool verbose)
    {
        _canInterface = new SlCanInterface(
            @interface,
            listenIds: [0x200+ ClusterLogicalAddress, 0x200 + TesterLogicalAddress, RxId, TxId],
            verbose: verbose);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposedValue)
        {
            if (disposing)
            {
                _canInterface.Dispose();
                // TODO: dispose managed state (managed objects)
            }

            // TODO: free unmanaged resources (unmanaged objects) and override finalizer
            // TODO: set large fields to null
            disposedValue = true;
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
