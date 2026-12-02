namespace BitFab.KW1281Test.CANBus;

internal sealed class CanFrame
{
    public ushort TimeStamp { get; set; }

    public ushort Id { get; set; }

    public byte[] Data { get; set; } = [];
}
