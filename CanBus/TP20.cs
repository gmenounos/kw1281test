using BitFab.KW1281Test.CANBus;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace BitFab.KW1281Test.CanBus;

/// <summary>
/// Manages communication using VW's proprietary TP2.0 protocol, which is used to tunnel
/// KWP2000 (and sometimes KWP1281) over CAN.
/// </summary>
internal class TP20 : ITP20
{
    public void Open()
    {
        _canInterface.Open();

        Log.WriteLine("Disconnecting...");
        Disconnect();

        Log.WriteLine($"Teaching the TP TX ID 0x{_txId:X3}...");
        _canInterface.WriteFrame(
            (ushort)(0x200 + _testerLogicalAddress),
            [_controllerLogicalAddress, 0xC0, Utils.LowByte(_txId)]);

        Log.WriteLine("Waiting for acknowledgment...");
        _canInterface.WaitForMatchingFrame(TP20.ExactMatch(
            (ushort)(0x200 + _controllerLogicalAddress),
            [_testerLogicalAddress, 0xD0, Utils.LowByte(_rxId)]));

        Log.WriteLine("Sending desired channel parameters...");
        _canInterface.WriteFrame(_txId, [0xA0, .. _channelParameters]);

        Log.WriteLine("Waiting for channel parameters acknowledgment...");
        _ = WaitForMatchingFrame(TP20.PrefixMatch([0xA1]));
    }

    public void SendPayloadWaitForAck(byte[] payload)
    {
        if (payload.Length > 7)
        {
            throw new ArgumentException("This only works for short payloads");
        }

        byte sn = 0;

        _canInterface.WriteFrame(_txId, [OpByte(ref sn, Op.NeedAckLastPkt), .. payload]);
        WaitForAck(sn);
    }

    public byte[] GetPayloadSendAck()
    {
        var (data, sn) = GetPayload();
        _canInterface.WriteFrame(_txId, [AckByte(ref sn)]);
        return data;
    }

    public void Disconnect()
    {
        _canInterface.WriteFrame(_txId, [0xA8]);
    }

    private CanFrame WaitForMatchingFrame(Predicate<byte[]> predicate)
    {
        return _canInterface.WaitForMatchingFrame(
            f => f.Id == _rxId && predicate(f.Data));
    }

    private void WaitForAck(byte sn)
    {
        _canInterface.WaitForMatchingFrame(TP20.ExactMatch(_rxId, [AckByte(ref sn)]));
    }

    /// <summary>
    /// https://icanhack.nl/knowledge-base/diagnostics/vw-tp20/#opcode-2
    /// </summary>
    private enum Op : byte
    {
        NeedAckMorePkts = 0x0, // Waiting for ACK, more packets follow(max block size reached)
        NeedAckLastPkt  = 0x1, // Waiting for ACK, last packet
        NoAckMorePkts   = 0x2, // Not waiting for ACK, more packets to follow
        NoAckLastPkt    = 0x3, // Not waiting for ACK, last packet
        Ack             = 0xB, // ACK, ready for more data
        AckNotReady     = 0x9, // ACK, not ready for more data
    }

    private static byte OpByte(ref byte sequenceNumber, Op op) =>
        (byte)(((byte)op << 4) | (sequenceNumber++ & 0x0F));

    private static byte AckByte(ref byte sequenceNumber) =>
        OpByte(ref sequenceNumber, Op.Ack);

    /// <summary>
    /// Read CAN frames and build a payload, which usually spans multiple frames.
    /// Returns the highest sequence number read + 1, which needed to send an ACK.
    /// </summary>
    private (byte[] Data, byte NextSequenceNumber) GetPayload()
    {
        var fragments = new List<Fragment>();

        while (true)
        {
            foreach (var frame in _canInterface.ReadFrames())
            {
                if (frame.Id != _rxId)
                {
                    continue;
                }
                if (frame.Data.Length == 0)
                {
                    throw new InvalidDataException(
                        "A transport frame contained no prefix byte.");
                }

                var prefix = frame.Data[0];
                var isFinal = (prefix & 0xf0) == 0x10;
                if (!isFinal && (prefix & 0xf0) != 0x20)
                {
                    throw new InvalidDataException(
                        $"Unexpected transport prefix 0x{prefix:X2}.");
                }

                var sequenceNumber = prefix & 0x0f;
                if (fragments.Count == 0 && sequenceNumber != 0)
                {
                    throw new InvalidDataException(
                        "The payload did not begin with sequence number 0.");
                }
                if (fragments.Any(fragment => fragment.SequenceNumber == sequenceNumber))
                {
                    throw new InvalidDataException(
                        $"The payload contained duplicate sequence number {sequenceNumber}.");
                }

                fragments.Add(new Fragment(
                    sequenceNumber,
                    isFinal,
                    frame.Data.AsSpan(1).ToArray()));

                if (isFinal)
                {
                    return CombineFragments(fragments);
                }
            }

            Thread.Sleep(1);
        }
    }

    private static (byte[] Data, byte NextSequenceNumber) CombineFragments(
        List<Fragment> fragments)
    {
        var ordered = fragments.OrderBy(fragment => fragment.SequenceNumber).ToArray();
        for (var index = 0; index < ordered.Length; index++)
        {
            if (ordered[index].SequenceNumber != index)
            {
                throw new InvalidDataException(
                    $"The fragments are missing sequence number {index}.");
            }
            if (ordered[index].IsFinal != (index == ordered.Length - 1))
            {
                throw new InvalidDataException(
                    "The final-frame prefix was not at the end of the sequence.");
            }
        }

        var response = new byte[ordered.Sum(fragment => fragment.Data.Length)];
        var offset = 0;
        foreach (var fragment in ordered)
        {
            fragment.Data.AsSpan().CopyTo(response.AsSpan(offset));
            offset += fragment.Data.Length;
        }
        return (response, (byte)(ordered[^1].SequenceNumber + 1));
    }

    private sealed record Fragment(
        int SequenceNumber,
        bool IsFinal,
        byte[] Data);

    private static Predicate<byte[]> ExactMatch(byte[] data) =>
        b => b.SequenceEqual(data);

    private static Predicate<byte[]> PrefixMatch(byte[] prefix) =>
        b => b.StartsWith(prefix);

    private static Predicate<CanFrame> ExactMatch(ushort id, byte[] data) =>
        f => f.Id == id && TP20.ExactMatch(data)(f.Data);

    private readonly ISlCanInterface _canInterface;
    private readonly byte _testerLogicalAddress;
    private readonly byte _controllerLogicalAddress;
    private readonly ushort _txId; // CAN id that tester should transmit
    private readonly ushort _rxId; // CAN id that tester should listen for
    private readonly List<byte> _channelParameters;

    public TP20(
        ISlCanInterface canInterface,
        byte testerLogicalAddress,
        byte clusterLogicalAddress,
        ushort txId,
        ushort rxId,
        byte[] channelParameters)
    {
        if (channelParameters.Length != 5)
        {
            throw new ArgumentException(
                "Must be exactly 5 channel parameters", nameof(channelParameters));
        }

        _canInterface = canInterface;
        _testerLogicalAddress = testerLogicalAddress;
        _controllerLogicalAddress = clusterLogicalAddress;
        _txId = txId;
        _rxId = rxId;
        _channelParameters = [.. channelParameters];
    }

    private bool _isDisposed;

    protected virtual void Dispose(bool disposing)
    {
        if (!_isDisposed)
        {
            if (disposing)
            {
                _canInterface.Dispose();
                // TODO: dispose managed state (managed objects)
            }

            // TODO: free unmanaged resources (unmanaged objects) and override finalizer
            // TODO: set large fields to null
            _isDisposed = true;
        }
    }

    // // TODO: override finalizer only if 'Dispose(bool disposing)' has code to free unmanaged resources
    // ~TP20()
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
