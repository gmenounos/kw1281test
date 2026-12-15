namespace BitFab.KW1281Test.Cluster;

internal class AudiA4B5VdoCluster
{
    public static bool IsB5Kombi(string ident)
    {
        return ident.Contains("B5_K") || // UK-NSI
            ident.Contains("B5-K"); // VDO
    }

    public static bool IsSupported(string ident, out string reasonNotSupported)
    {
        if (ident.Contains("B5-K")) // VDO
        {
            reasonNotSupported = string.Empty;
            return true;
        }
        else if (ident.Contains("B5_K")) // UK-NSI
        {
            reasonNotSupported = "UK-NSI clusters are not supported";
            return false;
        }
        else
        {
            reasonNotSupported = "Not a VDO B5 cluster";
            return false;
        }
    }

    /// <summary>
    /// Immo-equipped B5 VDO clusters (e.g. "8D0919861H B5-KOMBIINSTR. VDO D15")
    /// share the same "B5-K" identification marker as non-Immo ones (e.g.
    /// "8D0919033C B5-KOMBIINSTRUMENT D08" but report an immobilizer identity
    /// (e.g. "IMMO-IDENTNR: AUZ...") in their ReadIdent blocks.
    /// </summary>
    public static bool HasImmobilizer(string identText)
    {
        return identText.Contains("IMMO");
    }
}
