using BitFab.KW1281Test.CanBus;
using BitFab.KW1281Test.CANBus;
using System;
using System.IO.Ports;

namespace BitFab.KW1281Test.Interface;

internal class KWP1281OverCanInterface : IInterface
{
    public int ReadTimeout { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public int WriteTimeout { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }

    public void ClearReceiveBuffer()
    {
        throw new NotImplementedException();
    }

    public byte ReadByte()
    {
        throw new NotImplementedException();
    }

    public void SetBaudRate(int baudRate)
    {
    }

    public void SetBreak(bool on)
    {
        throw new NotImplementedException();
    }

    public void SetDtr(bool on)
    {
        throw new NotImplementedException();
    }

    public void SetParity(Parity parity)
    {
        throw new NotImplementedException();
    }

    public void SetRts(bool on)
    {
        throw new NotImplementedException();
    }

    public void WriteByteRaw(byte b)
    {
        throw new NotImplementedException();
    }

    const byte TesterLogicalAddress = 0;
    const byte ClusterLogicalAddress = 7;
    const ushort TxId = 0x7A0; // CAN id that tester should transmit
    const ushort RxId = 0x787; // CAN id that tester should listen for

    // Channel parameters
    const byte BlockSize = 0x03;
    const byte T1 = (0x1 << 6) | 45; // 0x6D (1 ms * 45 = 45 ms)
    const byte T2 = (0x2 << 6) | 45; // 0xAD (10 ms * 45 = 450 ms)
    const byte T3 = (0x1 << 6) | 5;  // 0x45 (1 ms * 5 = 5 ms)
    const byte T4 = (0x3 << 6) | 10; // 0xCA (100 ms * 10 = 1 s)

    private readonly ITP20 _tp20;

    public KWP1281OverCanInterface(
        IInterface serialInterface,
        bool verbose = false)
    {
        var canInterface = new SlCanInterface(
            serialInterface,
            listenIds: [0x200 + ClusterLogicalAddress, 0x200 + TesterLogicalAddress, RxId, TxId],
            verbose: verbose);

        _tp20 = new TP20(
            canInterface,
            TesterLogicalAddress,
            ClusterLogicalAddress,
            TxId,
            RxId,
            [BlockSize, T1, T2, T3, T4]);
    }

    private bool isDisposed;

    protected virtual void Dispose(bool disposing)
    {
        if (!isDisposed)
        {
            if (disposing)
            {
                _tp20.Dispose();
                // TODO: dispose managed state (managed objects)
            }

            // TODO: free unmanaged resources (unmanaged objects) and override finalizer
            // TODO: set large fields to null
            isDisposed = true;
        }
    }

    // // TODO: override finalizer only if 'Dispose(bool disposing)' has code to free unmanaged resources
    // ~KWP1281OverCanInterface()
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
