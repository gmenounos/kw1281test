using BitFab.KW1281Test.Cluster;
using Shouldly;

namespace BitFab.KW1281Test.Tests.Cluster
{
    [TestClass]
    public class VdoClusterTests
    {
        [TestMethod]
        [DataRow("MPV300LL 00.90", (byte[])[0x3F, 0x38, 0x43, 0x38])]
        [DataRow("MPV300LL 02.00", (byte[])[0x3B, 0x47, 0x03, 0x02])]
        [DataRow("MPV300LL 03.00", (byte[])[0x43, 0x43, 0x43, 0x39])]
        [DataRow("MPV300LL 04.00", (byte[])[0x38, 0x47, 0x34, 0x3A])]
        [DataRow("MPV300MH 01.00", null)]
        [DataRow("MPV500LL 00.90", (byte[])[0x3F, 0x38, 0x43, 0x38])]
        [DataRow("MPV501MH 01.00", (byte[])[0x38, 0x47, 0x34, 0x3A])]
        [DataRow("MPV501MH 06.00", null)]
        [DataRow("SS5500LM 01.00", (byte[])[0x40, 0x39, 0x39, 0x38])]
        [DataRow("SS5501LM 01.00", (byte[])[0x3C, 0x34, 0x47, 0x35])]
        [DataRow("SS5501LM 00.80", (byte[])[0x36, 0x3B, 0x36, 0x3D])]
        [DataRow("SS5501ML 01.00", (byte[])[0x3C, 0x34, 0x47, 0x35])]
        [DataRow("SS5501ML 00.80", (byte[])[0x36, 0x3B, 0x36, 0x3D])]
        [DataRow("S599CAA  00.80", (byte[])[0x3D, 0x39, 0x3B, 0x35])]
        [DataRow("VAT500LL 01.00", (byte[])[0x01, 0x04, 0x3D, 0x35])]
        [DataRow("VAT500LL 01.20", (byte[])[0x01, 0x04, 0x3D, 0x35])]
        [DataRow("VAT500MH 01.10", (byte[])[0x01, 0x04, 0x3D, 0x35])]
        [DataRow("VBK700LL 01.00", (byte[])[0x3A, 0x39, 0x31, 0x43])]
        [DataRow("VBK700LL 00.96", (byte[])[0x3A, 0x39, 0x31, 0x43])]
        [DataRow("VBKX00MH 01.00", (byte[])[0x3A, 0x39, 0x31, 0x43])]
        [DataRow("VWK501LL 01.00", (byte[])[0x36, 0x3D, 0x3E, 0x47])]
        [DataRow("VWK501MH 01.10", (byte[])[0x39, 0x34, 0x34, 0x40])]
        [DataRow("VWK503MH 09.00", (byte[])[0x3E, 0x35, 0x3D, 0x3A])]
        [DataRow("VWK503LL 09.00", (byte[])[0x3E, 0x35, 0x3D, 0x3A])]
        [DataRow("VSQX01LM 01.00", (byte[])[0x31, 0x39, 0x34, 0x46])]
        [DataRow("VSQX01LM 01.10", (byte[])[0x43, 0x43, 0x3D, 0x37])]
        [DataRow("VSQX01LM 01.20", (byte[])[0x3D, 0x36, 0x40, 0x36])]
        [DataRow("VT5X02LL 09.40", (byte[])[0x36, 0x3F, 0x45, 0x42])]
        [DataRow("VT5X02LL 09.00", (byte[])[0x38, 0x39, 0x3A, 0x47])]
        [DataRow("VQMJ06LM 09.00", (byte[])[0x35, 0x3D, 0x47, 0x3E])]
        [DataRow("VQMJ07LM 09.00", (byte[])[0x34, 0x3F, 0x43, 0x39])]
        [DataRow("VQMJ07LM 08.40", (byte[])[0x34, 0x3F, 0x43, 0x39])]
        [DataRow("VKQ501HH 09.00", (byte[])[0x34, 0x3F, 0x43, 0x39])]
        public void GetClusterUnlockCodes_ReturnsCorrectCode(
            string softwareVersion, byte[] unlockCode)
        {
            var actualUnlockCodes = VdoCluster.GetClusterUnlockCodes(softwareVersion);
            if (unlockCode == null)
            {
                actualUnlockCodes.Count.ShouldBeGreaterThan(1);
            }
            else
            {
                actualUnlockCodes.Count.ShouldBe(1);
                actualUnlockCodes[0].ShouldBe(unlockCode);
            }
        }

        [TestMethod]
        [DataRow((byte[])[0x01, 0x04, 0x3D, 0x35])]
        [DataRow((byte[])[0x31, 0x39, 0x34, 0x46])]
        [DataRow((byte[])[0x34, 0x3F, 0x43, 0x39])]
        [DataRow((byte[])[0x35, 0x3D, 0x47, 0x3E])]
        [DataRow((byte[])[0x36, 0x3B, 0x36, 0x3D])]
        [DataRow((byte[])[0x36, 0x3D, 0x3E, 0x47])]
        [DataRow((byte[])[0x36, 0x3F, 0x45, 0x42])]
        [DataRow((byte[])[0x38, 0x39, 0x3A, 0x47])]
        [DataRow((byte[])[0x38, 0x47, 0x34, 0x3A])]
        [DataRow((byte[])[0x39, 0x34, 0x34, 0x40])]
        [DataRow((byte[])[0x3A, 0x39, 0x31, 0x43])]
        [DataRow((byte[])[0x3B, 0x47, 0x03, 0x02])]
        [DataRow((byte[])[0x3C, 0x34, 0x47, 0x35])]
        [DataRow((byte[])[0x3D, 0x36, 0x40, 0x36])]
        [DataRow((byte[])[0x3D, 0x39, 0x3B, 0x35])]
        [DataRow((byte[])[0x3E, 0x35, 0x3D, 0x3A])]
        [DataRow((byte[])[0x3F, 0x38, 0x43, 0x38])]
        [DataRow((byte[])[0x40, 0x39, 0x39, 0x38])]
        [DataRow((byte[])[0x43, 0x43, 0x3D, 0x37])]
        [DataRow((byte[])[0x43, 0x43, 0x43, 0x39])]
        public void ClusterUnlockCodes_ContainsKnownCodes(byte[] unlockCode)
        {
            foreach (var code in VdoCluster.ClusterUnlockCodes)
            {
                if (code.SequenceEqual(unlockCode))
                {
                    return; // Found the code, no need to check further
                }
            }
            Assert.Fail($"Unlock code {BitConverter.ToString(unlockCode)} not found in known codes.");
        }

        /// <summary>
        /// Real seed/key pairs captured from a diagnostic tool.
        /// </summary>
        [TestMethod]
        [DataRow(
            new byte[] { 0xa4, 0xef, 0x52, 0xe1, 0x06, 0x7f, 0x36, 0x1f, 0x06, 0x00 },
            new byte[] { 0x07, 0xdd, 0xb1, 0x00, 0x78, 0x00, 0x92 })]
        [DataRow(
            new byte[] { 0x78, 0xc5, 0xf7, 0x8d, 0x06, 0x8f, 0x8b, 0xdf, 0x06, 0x00 },
            new byte[] { 0x07, 0x2e, 0xa8, 0x00, 0x78, 0x00, 0x22 })]
        [DataRow(
            new byte[] { 0x5c, 0x41, 0xb7, 0x85, 0xda, 0x14, 0x7e, 0x61, 0x06, 0x00 },
            new byte[] { 0x07, 0xd8, 0x57, 0x00, 0x88, 0x00, 0xa6 })]
        public void FindKey_AudiC5Seed0600_MatchesRealCapturedKey(byte[] seed, byte[] expectedKey)
        {
            var key = VdoKeyFinder.FindKey(seed, accessLevel: 7);

            key.ShouldBe(expectedKey);
        }

        [TestMethod]
        [DataRow((byte)0x09)]
        [DataRow((byte)0x42)] // Unexpected suffix falls back to the 01 00 table
        public void FindKey_Level8WithoutLevel8Secret_ThrowsInvalidOperation(byte suffix)
        {
            byte[] seed = [0x00, 0x01, 0x00, 0x02, 0x00, 0x03, 0x00, 0x04, suffix, 0x00];

            Should.Throw<InvalidOperationException>(() => VdoKeyFinder.FindKey(seed, accessLevel: 8));
        }

        [TestMethod]
        public void FindKey_AudiC5Seed0600_SupportsLevel8()
        {
            byte[] seed = [0x00, 0x01, 0x00, 0x02, 0x00, 0x03, 0x00, 0x04, 0x06, 0x00];

            VdoKeyFinder.FindKey(seed, accessLevel: 8)[0].ShouldBe((byte)0x08);
        }

        [TestMethod]
        public void ClusterUnlockCodes_ContainsNoDuplicates()
        {
            var seenCodes = new HashSet<string>();

            foreach (var code in VdoCluster.ClusterUnlockCodes)
            {
                var codeString = BitConverter.ToString(code);
                if (seenCodes.Contains(codeString))
                {
                    Assert.Fail($"Duplicate unlock code found: {codeString}");
                }
                seenCodes.Add(codeString);
            }
        }

        [TestMethod]
        [DataRow(new byte[] { 0x00, 0x00, 0x43, 0x01 }, "$00 $00 C $01")]
        public void SoftwareVersionToString_FormatsVersionCorrectly(
            byte[] versionBytes, string versionString)
        {
            VdoCluster.SoftwareVersionToString([.. versionBytes]).ShouldBe(versionString);
        }
    }
}
