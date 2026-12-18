namespace NordicHearthClose.Api.SafT;

/// <summary>
/// Every constant the export writes that does not come from recorded data. The company, its
/// address and the cash register are fictitious, and the file says so itself. These values are
/// code, not configuration, so a deployment cannot quietly drop the demo markings.
/// </summary>
public static class SafTDemoProfile
{
    public const string HeaderComment =
        "Unsigned portfolio demo. Fictitious company. Not a cash register system. Not for submission.";

    /// <summary>The XSD requires the element; it is empty because nothing here is signed.</summary>
    public const string Signature = "";
    public const string KeyVersion = "DEMO-UNSIGNED";

    public const string AuditfileVersion = "1.0";
    public const string SoftwareDescription = "Nordic Hearth Close (portfolio demo)";
    public const string SoftwareVersion = "1.0-demo";
    public const string SoftwareCompanyName = "Portfolio demo (fictitious)";

    public const string CompanyIdent = "999999999";
    public const string CompanyName = "Nordic Hearth (DEMO, fictitious)";
    public const string StreetName = "Demogata (fictitious)";
    public const string StreetNumber = "1";
    public const string City = "Oslo";
    public const string PostalCode = "0000";
    public const string Country = "NO";
    public const string LocationName = "Nordic Hearth Oslo (DEMO, fictitious)";

    public const string RegisterId = "NHC-DEMO-1";
    public const string RegisterDescription = "Simulated register for online orders (demo)";

    public const string Currency = "NOK";

    /// <summary>vatCodeDetail/dateOfEntry is required; this demo keeps no VAT code history.</summary>
    public const string VatCodeDateOfEntry = "2026-01-01";
}
