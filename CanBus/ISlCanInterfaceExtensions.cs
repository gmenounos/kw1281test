using System;

namespace BitFab.KW1281Test.CANBus;

internal static class ISlCanInterfaceExtensions
{
    /// <summary>
    /// Convenience method that constructs the CanFrame and writes it.
    /// </summary>
    public static void WriteFrame(
        this ISlCanInterface slCanInterface,
        ushort id, byte[] data)
    {
        slCanInterface.WriteFrame(
            new CanFrame { Id = id, Data = data });
    }

    /// <summary>
    /// Reads frames until one matches.
    /// </summary>
    public static CanFrame WaitForMatchingFrame(
        this ISlCanInterface slCanInterface,
        Predicate<CanFrame> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);

        while (true)
        {
            var frame = slCanInterface.ReadFramesUntilMatch(predicate);
            if (frame is not null)
            {
                return frame;
            }
        }
    }
}
