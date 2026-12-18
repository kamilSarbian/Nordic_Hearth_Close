using System.Xml.Linq;

namespace NordicHearthClose.Api.SafT;

/// <summary>
/// Checks what the official XSD means to check but does not: its key/keyref selectors use
/// unprefixed names, which match nothing in the document's namespace.
/// </summary>
public static class SafTCodeValidator
{
    private static readonly XNamespace Ns = SafTCashRegisterBuilder.Ns;

    private static readonly (string Element, string BasicType)[] CodedElements =
    [
        ("eventType", SafTCodes.EventType),
        ("paymentType", SafTCodes.PaymentType),
        ("artGroupID", SafTCodes.ArticleGroupType),
        ("transType", SafTCodes.TransactionType),
        ("lineType", SafTCodes.LineType),
    ];

    /// <summary>
    /// One message per problem; empty when every code used in the file is defined once in
    /// company/basics with the right basicType, or in company/vatCodeDetails.
    /// </summary>
    public static IReadOnlyList<string> Validate(XDocument document)
    {
        var company = document.Root?.Element(Ns + "company");
        if (company is null)
        {
            return ["The file has no company element."];
        }

        var problems = new List<string>();
        var basics = company.Elements(Ns + "basics").Elements(Ns + "basic")
            .Select(b => (Type: b.Element(Ns + "basicType")?.Value, Id: b.Element(Ns + "basicID")?.Value))
            .ToList();
        var vatCodes = company.Elements(Ns + "vatCodeDetails").Elements(Ns + "vatCodeDetail")
            .Select(v => v.Element(Ns + "vatCode")?.Value)
            .ToList();

        problems.AddRange(Duplicates(basics.Select(b => b.Id)).Select(id => $"basicID '{id}' is defined more than once."));
        problems.AddRange(Duplicates(vatCodes).Select(code => $"vatCode '{code}' is defined more than once."));

        var used = company.Elements(Ns + "location").Descendants().ToList();
        foreach (var (element, basicType) in CodedElements)
        {
            var defined = basics.Where(b => b.Type == basicType).Select(b => b.Id).ToHashSet();
            problems.AddRange(Undefined(used, element, defined)
                .Select(code => $"{element} '{code}' is not defined in basics with basicType {basicType}."));
        }

        problems.AddRange(Undefined(used, "vatCode", vatCodes.ToHashSet())
            .Select(code => $"vatCode '{code}' is not defined in vatCodeDetails."));
        return problems;
    }

    private static IEnumerable<string> Undefined(IEnumerable<XElement> used, string element, HashSet<string?> defined) =>
        used.Where(e => e.Name == Ns + element).Select(e => e.Value).Distinct().Where(code => !defined.Contains(code));

    private static IEnumerable<string?> Duplicates(IEnumerable<string?> values) =>
        values.GroupBy(v => v).Where(g => g.Count() > 1).Select(g => g.Key);
}
