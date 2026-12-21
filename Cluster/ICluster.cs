namespace BitFab.KW1281Test.Cluster;

/// <summary>
/// Cluster-specific special functions for EEPROM access and reset.
/// </summary>
internal interface ICluster
{
    void UnlockForEepromReadWrite();

    string DumpEeprom(
        uint? address, uint? length, string? dumpFileName,
        byte? maxReadLength = null);

    void WriteEeprom(uint? address, byte[] bytes);

    void Reset();
}
