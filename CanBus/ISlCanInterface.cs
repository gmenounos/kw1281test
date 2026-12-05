using System;

namespace BitFab.KW1281Test.CANBus;

internal interface ISlCanInterface : IDisposable
{
    void Open();

    CanFrame[] ReadFrames();

    void WriteFrame(CanFrame frame);

    void Close();

    CanFrame? ReadFramesUntilMatch(Predicate<CanFrame> predicate);
}
