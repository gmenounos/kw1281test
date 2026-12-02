using BitFab.KW1281Test.CANBus;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace BitFab.KW1281Test.CanBus;

/// <summary>
/// Helper functions for dealing with VW's proprietary TP2.0 protocol, which is used to tunnel
/// KWP2000 over CAN.
/// </summary>
internal static class TP20
{
    public static byte[] GetKwp2000ResponseAndSendAck(
        ISlCanInterface slCanInterface, ushort id, ushort ackId)
    {
        var (data, highestSequenceNumber) = GetKWP2000Response(slCanInterface, id);
        slCanInterface.WriteFrame(ackId, [BuildAck(highestSequenceNumber)]);
        return data;
    }

    private static byte BuildAck(byte sequenceNumber) =>
        (byte)(0xB0 | (++sequenceNumber & 0x0F));

    /// <summary>
    /// Read CAN frames and build a KWP2000 response, which usually spans multiple frames.
    /// Returns the highest sequence number read, which needed to send an ACK.
    /// </summary>
    private static (byte[] Data, byte HighestSequenceNumber) GetKWP2000Response(
        ISlCanInterface slCanInterface, ushort id)
    {
        var fragments = new List<Kwp2000Fragment>();

        while (true)
        {
            foreach (var frame in slCanInterface.ReadFrames())
            {
                if (frame.Id != id)
                {
                    continue;
                }
                if (frame.Data.Length == 0)
                {
                    throw new InvalidDataException(
                        "A KWP2000 transport frame contained no prefix byte.");
                }

                var prefix = frame.Data[0];
                var isFinal = (prefix & 0xf0) == 0x10;
                if (!isFinal && (prefix & 0xf0) != 0x20)
                {
                    throw new InvalidDataException(
                        $"Unexpected KWP2000 transport prefix 0x{prefix:X2}.");
                }

                var sequenceNumber = prefix & 0x0f;
                if (fragments.Count == 0 && sequenceNumber != 0)
                {
                    throw new InvalidDataException(
                        "The KWP2000 response did not begin with sequence number 0.");
                }
                if (fragments.Any(fragment => fragment.SequenceNumber == sequenceNumber))
                {
                    throw new InvalidDataException(
                        $"The KWP2000 response contained duplicate sequence number {sequenceNumber}.");
                }

                fragments.Add(new Kwp2000Fragment(
                    sequenceNumber,
                    isFinal,
                    frame.Data.AsSpan(1).ToArray()));

                if (isFinal)
                {
                    return CombineKWP2000Fragments(fragments);
                }
            }

            Thread.Sleep(1);
        }
    }

    private static (byte[] Data, byte HighestSequenceNumber) CombineKWP2000Fragments(
        List<Kwp2000Fragment> fragments)
    {
        var ordered = fragments.OrderBy(fragment => fragment.SequenceNumber).ToArray();
        for (var index = 0; index < ordered.Length; index++)
        {
            if (ordered[index].SequenceNumber != index)
            {
                throw new InvalidDataException(
                    $"The KWP2000 response is missing sequence number {index}.");
            }
            if (ordered[index].IsFinal != (index == ordered.Length - 1))
            {
                throw new InvalidDataException(
                    "The KWP2000 final-frame prefix was not at the end of the sequence.");
            }
        }

        var response = new byte[ordered.Sum(fragment => fragment.Data.Length)];
        var offset = 0;
        foreach (var fragment in ordered)
        {
            fragment.Data.AsSpan().CopyTo(response.AsSpan(offset));
            offset += fragment.Data.Length;
        }
        return (response, (byte)ordered[^1].SequenceNumber);
    }

    private sealed record Kwp2000Fragment(
        int SequenceNumber,
        bool IsFinal,
        byte[] Data);
}
