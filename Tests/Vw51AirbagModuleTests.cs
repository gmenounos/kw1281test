using BitFab.KW1281Test.Airbag;
using Shouldly;

namespace BitFab.KW1281Test.Tests;

[TestClass]
public class Vw51AirbagModuleTests
{
    private static Vw51AirbagModule Module(string ident) => new(null!, ident);

    [TestMethod]
    [DataRow("6Q0909605A 0F AIRBAG VW5 02 0004", Vw51AirbagModule.ModuleVersion.VW5)]
    [DataRow("1J0909607 AIRBAG VW3", Vw51AirbagModule.ModuleVersion.VW3)]
    [DataRow("1J0 909 607 AIRBAG VW-3", Vw51AirbagModule.ModuleVersion.VW3)]
    [DataRow("6Q0909605C AIRBAG VW51 05 0005", Vw51AirbagModule.ModuleVersion.VW51)]
    [DataRow("1C0909605F AIRBAG VW61 04 0002", Vw51AirbagModule.ModuleVersion.VW61)]
    public void IsSupportedIdent_SelectsVersionAnd512ByteImageForVw3Vw5(
        string ident, Vw51AirbagModule.ModuleVersion expected)
    {
        var module = Module(ident);

        module.IsSupportedIdent(ident, out _).ShouldBeTrue();
        module.EepromSize.ShouldBe(expected switch
        {
            Vw51AirbagModule.ModuleVersion.VW61 => 768,
            _ => 512
        });
    }

    [TestMethod]
    [DataRow("6Q0909605 AIRBAG VW5")]      // VW5 profile is only known for the A suffix
    [DataRow("6Q0909605A AIRBAG VW52")]    // Different family
    [DataRow("1J0909607 B AIRBAG VW3")]    // Index letter: layout unknown
    [DataRow("1J0909608 AIRBAG VW3")]      // Different part number
    [DataRow("1J0909607 AIRBAG")]          // No family
    public void IsSupportedIdent_RejectsNearMisses(string ident)
    {
        Module(ident).IsSupportedIdent(ident, out var reason).ShouldBeFalse();
        reason.ShouldNotBeEmpty();
    }

    [TestMethod]
    [DataRow("6Q0909605A 0F AIRBAG VW5 02 0004")]
    [DataRow("1J0909607 AIRBAG VW3")]
    public void Vw3Vw5_AreReadOnly(string ident)
    {
        var module = Module(ident);
        module.IsSupportedIdent(ident, out _).ShouldBeTrue();

        // Thrown before any communication, so the null dialog is never touched.
        Should.Throw<NotSupportedException>(() => module.ClearCrashData());
        Should.Throw<NotSupportedException>(() => module.LoadEeprom(0, [0x00]));
    }
}
