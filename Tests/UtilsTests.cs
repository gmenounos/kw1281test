using Shouldly;

namespace BitFab.KW1281Test.Tests;

[TestClass]
public class UtilsTests
{
    [TestMethod]
    [DataRow(new byte[0], "")]
    [DataRow(new byte[] { 31 }, "$1F")]
    [DataRow(new byte[] { 32 }, " ")]
    [DataRow(new byte[] { 126 }, "~")]
    [DataRow(new byte[] { 127 }, "$7F")]
    [DataRow(new byte[] { (byte)'A', (byte)'B' }, "AB")]
    [DataRow(new byte[] { (byte)'A', (byte)'B', 0x07 }, "AB $07")]
    [DataRow(new byte[] { (byte)'A', (byte)'B', 0x07, 0x09 }, "AB $07 $09")]
    [DataRow(new byte[] { (byte)'A', (byte)'B', 0x07, 0x09, (byte)'C', (byte)'D' }, "AB $07 $09 CD")]
    [DataRow(new byte[] { 0x03, 0x04, (byte)'A', (byte)'B', 0x05, 0x06 }, "$03 $04 AB $05 $06")]
    public void DumpMixedContent(byte[] content, string expectedDump)
    {
        var actualDump = Utils.DumpMixedContent(content);
        actualDump.ShouldBe(expectedDump);
    }

    [TestMethod]
    public void WriteDump_Success_ReplacesFileAndLeavesNoSideFiles()
    {
        var fileName = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(fileName, [0x42]);

            Utils.WriteDump(
                (addr, len) => [.. Enumerable.Range((int)addr, len).Select(i => (byte)i)],
                startAddr: 0, length: 20, maxReadLength: 8, fileName);

            File.ReadAllBytes(fileName).ShouldBe(Enumerable.Range(0, 20).Select(i => (byte)i).ToArray());
            File.Exists(fileName + ".part").ShouldBeFalse();
            File.Exists(fileName + ".incomplete").ShouldBeFalse();
        }
        finally
        {
            File.Delete(fileName);
        }
    }

    [TestMethod]
    public void WriteDump_ShortBlock_KeepsPreviousFileAndSavesIncompleteDump()
    {
        var fileName = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(fileName, [0x42]);

            Should.Throw<UnableToProceedException>(() => Utils.WriteDump(
                (addr, len) => addr == 8 ? [] : [.. Enumerable.Repeat((byte)0xAA, len)],
                startAddr: 0, length: 20, maxReadLength: 8, fileName));

            File.ReadAllBytes(fileName).ShouldBe([0x42]);
            File.Exists(fileName + ".part").ShouldBeFalse();
            var incomplete = File.ReadAllBytes(fileName + ".incomplete");
            incomplete.Length.ShouldBe(20);
            incomplete.Skip(8).Take(8).ShouldAllBe(b => b == 0x00);
        }
        finally
        {
            File.Delete(fileName);
            File.Delete(fileName + ".incomplete");
        }
    }

    [TestMethod]
    public void WriteDump_ReadThrows_KeepsPreviousFile()
    {
        var fileName = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(fileName, [0x42]);

            Should.Throw<InvalidOperationException>(() => Utils.WriteDump(
                (addr, len) => addr == 0 ? [.. new byte[len]] : throw new InvalidOperationException("timeout"),
                startAddr: 0, length: 20, maxReadLength: 8, fileName));

            File.ReadAllBytes(fileName).ShouldBe([0x42]);
        }
        finally
        {
            File.Delete(fileName);
            File.Delete(fileName + ".part");
        }
    }
}
