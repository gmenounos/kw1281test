using System;

namespace BitFab.KW1281Test.CanBus;

internal interface ITP20 : IDisposable
{
    void Open();

    void SendPayloadWaitForAck(byte[] payload);

    byte[] GetPayloadSendAck();

    void Disconnect();
}
