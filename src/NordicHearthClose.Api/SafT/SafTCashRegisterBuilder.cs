using System.Xml.Linq;
using NordicHearthClose.Api.Closing;
using NordicHearthClose.Api.Configuration;
using NordicHearthClose.Api.Domain;
using static NordicHearthClose.Api.SafT.SafTFormat;

namespace NordicHearthClose.Api.SafT;

/// <summary>
/// One Z report to export: its stored snapshot, the transactions it includes and the
/// accumulated gross of all reports up to and including it.
/// </summary>
public sealed record SafTReport(ZReport Report, IReadOnlyList<SalesTransaction> Transactions, long GrandTotal);

/// <summary>
/// Builds a SAF-T Cash Register 1.00 document. Pure: no clock, no I/O. The XSD uses
/// xsd:sequence throughout, so the element order below is part of the format.
/// </summary>
public static class SafTCashRegisterBuilder
{
    public static readonly XNamespace Ns = "urn:StandardAuditFile-Taxation-CashRegister:NO";

    private const string None = "None";
    private const string Zero = "0";
    private const string ZeroAmount = "0.00";

    public static XDocument Build(
        DateOnly from,
        DateOnly to,
        DateTimeOffset createdAt,
        IReadOnlyList<SafTReport> reports,
        SafTOptions options)
    {
        return new XDocument(
            new XElement(Ns + "auditfile",
                Header(from, to, createdAt),
                new XElement(Ns + "company",
                    El("companyIdent", SafTDemoProfile.CompanyIdent),
                    El("companyName", SafTDemoProfile.CompanyName),
                    El("taxRegistrationCountry", SafTDemoProfile.Country),
                    StreetAddress(),
                    VatCodeDetails(),
                    Basics(reports, options),
                    new XElement(Ns + "location",
                        El("name", SafTDemoProfile.LocationName),
                        StreetAddress(),
                        new XElement(Ns + "cashregister",
                            El("registerID", SafTDemoProfile.RegisterId),
                            El("regDesc", SafTDemoProfile.RegisterDescription),
                            reports.Select(ZReportEvent),
                            reports.SelectMany(r => r.Transactions.Select(t => CashTransaction(t, r.Report.ReportNumber))))))));
    }

    private static XElement Header(DateOnly from, DateOnly to, DateTimeOffset createdAt) =>
        new(Ns + "header",
            El("fiscalYear", Number(from.Year)),
            El("startDate", Date(from)),
            El("endDate", Date(to)),
            El("curCode", SafTDemoProfile.Currency),
            El("dateCreated", Date(createdAt)),
            El("timeCreated", Time(createdAt)),
            El("softwareDesc", SafTDemoProfile.SoftwareDescription),
            El("softwareVersion", SafTDemoProfile.SoftwareVersion),
            El("softwareCompanyName", SafTDemoProfile.SoftwareCompanyName),
            El("auditfileVersion", SafTDemoProfile.AuditfileVersion),
            El("headerComment", SafTDemoProfile.HeaderComment));

    private static XElement StreetAddress() =>
        new(Ns + "streetAddress",
            El("streetname", SafTDemoProfile.StreetName),
            El("number", SafTDemoProfile.StreetNumber),
            El("city", SafTDemoProfile.City),
            El("postalCode", SafTDemoProfile.PostalCode),
            El("country", SafTDemoProfile.Country));

    private static XElement VatCodeDetails() =>
        new(Ns + "vatCodeDetails",
            SafTCodes.VatCodes.Select(v => new XElement(Ns + "vatCodeDetail",
                El("vatCode", v.Code),
                El("dateOfEntry", SafTDemoProfile.VatCodeDateOfEntry),
                El("vatDesc", v.Description),
                El("standardVatCode", v.StandardCode))));

    private static XElement Basics(IReadOnlyList<SafTReport> reports, SafTOptions options)
    {
        var articleGroups = reports
            .SelectMany(r => r.Report.Categories)
            .Select(c => c.Category)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(c => Basic(SafTCodes.ArticleGroupType, SafTCodes.ArticleGroupIdFor(c), options.ArticleGroupCodeFor(c), Text(c)));
        var noSales = reports.Any(r => r.Report.Categories.Count == 0)
            ? Basic(SafTCodes.ArticleGroupType, SafTCodes.NoSalesArticleGroup, SafTOptions.OtherArticleGroup, "No sales in the Z report")
            : null;

        return new XElement(Ns + "basics",
            articleGroups,
            noSales,
            Basic(SafTCodes.LineType, SafTCodes.SaleLine, null, "Sale line"),
            Basic(SafTCodes.TransactionType, SafTCodes.CashSale, "11001", "Cash sale"),
            SafTCodes.PaymentCodes.Select(p => Basic(SafTCodes.PaymentType, p.Code, p.PredefinedId, p.Description)),
            Basic(SafTCodes.EventType, SafTCodes.ZReport, "13009", "Z report"));
    }

    private static XElement Basic(string type, string id, string? predefinedId, string description) =>
        new(Ns + "basic",
            El("basicType", type),
            El("basicID", id),
            predefinedId is null ? null : El("predefinedBasicID", predefinedId),
            El("basicDesc", description));

    private static XElement ZReportEvent(SafTReport item)
    {
        var report = item.Report;
        var number = Number(report.ReportNumber);
        return new XElement(Ns + "event",
            El("eventID", $"{SafTCodes.ZReport}-{number}"),
            El("eventType", SafTCodes.ZReport),
            El("eventDate", Date(report.ClosedAt)),
            El("eventTime", Time(report.ClosedAt)),
            El("eventText", $"Z report {number} for business date {Date(report.BusinessDate)}"),
            new XElement(Ns + "eventReport",
                El("reportID", number),
                El("reportType", "Z report"),
                El("companyIdent", SafTDemoProfile.CompanyIdent),
                El("companyName", SafTDemoProfile.CompanyName),
                El("reportDate", Date(report.ClosedAt)),
                El("reportTime", Time(report.ClosedAt)),
                El("registerID", SafTDemoProfile.RegisterId),
                new XElement(Ns + "reportTotalCashSales", El("totalCashSaleAmnt", Amount(report.GrossTotal))),
                ReportArticleGroups(item),
                ReportPayments(report),
                ReportVat(report),
                El("reportOpeningChangeFloat", ZeroAmount),
                El("reportReceiptNum", Zero),
                El("reportOpenCashBoxNum", Zero),
                ZeroCounter("reportReceiptCopy"),
                ZeroCounter("reportReceiptProforma"),
                ZeroCounter("reportReturn"),
                ZeroCounter("reportDiscount"),
                ZeroCounter("reportVoidTrans"),
                ZeroRow("reportCorrLines", "reportCorrLine", "corrLineType", "corrLine"),
                ZeroRow("reportPriceInquiries", "reportPriceInquiry", "priceInquiryGroup", "priceInquiry"),
                ZeroRow("reportOtherCorrs", "reportOtherCorr", "otherCorrType", "otherCorr"),
                ZeroCounter("reportReceiptDelivery"),
                ZeroCounter("reportTraining"),
                El("reportGrandTotalSales", Amount(item.GrandTotal)),
                El("reportGrandTotalReturn", ZeroAmount),
                El("reportGrandTotalSalesNet", Amount(item.GrandTotal))));
    }

    // The XSD requires at least one row in each of the three breakdowns below, so a report
    // without sales (an empty day closed by hand) gets explicit zero rows.
    private static XElement ReportArticleGroups(SafTReport item)
    {
        var rows = item.Report.Categories
            .Select(c => ArticleGroupRow(
                SafTCodes.ArticleGroupIdFor(c.Category),
                item.Transactions.Count(t => t.Lines.Any(l => l.Category == c.Category)),
                c.Gross))
            .DefaultIfEmpty(ArticleGroupRow(SafTCodes.NoSalesArticleGroup, 0, 0));
        return new XElement(Ns + "reportArtGroups", rows);
    }

    private static XElement ArticleGroupRow(string id, int transactions, long gross) =>
        new(Ns + "reportArtGroup",
            El("artGroupID", id),
            El("artGroupNum", Number(transactions)),
            El("artGroupAmnt", Amount(gross)));

    private static XElement ReportPayments(ZReport report)
    {
        var rows = report.PaymentProviders
            .Select(p => PaymentRow(SafTCodes.PaymentCodeFor(p.PaymentProvider).Code, p.Count, p.Gross))
            .DefaultIfEmpty(PaymentRow(SafTCodes.PaymentCodes[0].Code, 0, 0));
        return new XElement(Ns + "reportPayments", rows);
    }

    private static XElement PaymentRow(string code, int transactions, long gross) =>
        new(Ns + "reportPayment",
            El("paymentType", code),
            El("paymentNum", Number(transactions)),
            El("paymentAmnt", Amount(gross)));

    private static XElement ReportVat(ZReport report)
    {
        var rows = report.VatRates.Count > 0
            ? report.VatRates.Select(v => VatRow(v.RateBps, v.Net, v.Vat))
            : SafTCodes.VatCodes.Select(v => VatRow(v.RateBps, 0, 0));
        return new XElement(Ns + "reportCashSalesVat", rows);
    }

    private static XElement VatRow(int rateBps, long net, long vat) =>
        new(Ns + "reportCashSaleVat",
            El("vatCode", SafTCodes.VatCodeFor(rateBps).Code),
            El("vatPerc", Percent(rateBps)),
            El("cashSaleAmnt", Amount(net)),
            El("vatAmnt", Amount(vat)));

    private static XElement[] ZeroCounter(string prefix) =>
        [El(prefix + "Num", Zero), El(prefix + "Amnt", ZeroAmount)];

    private static XElement ZeroRow(string container, string row, string typeElement, string prefix) =>
        new(Ns + container, new XElement(Ns + row, El(typeElement, None), ZeroCounter(prefix)));

    private static XElement CashTransaction(SalesTransaction transaction, int reportNumber) =>
        new(Ns + "cashtransaction",
            El("nr", transaction.PublicOrderNumber),
            El("transID", transaction.PublicOrderNumber),
            El("transType", SafTCodes.CashSale),
            El("transAmntIn", Amount(transaction.TotalAmount)),
            El("transAmntEx", Amount(transaction.Lines.Sum(l => l.NetAmount))),
            El("amntTp", "C"),
            El("transDate", Date(transaction.SucceededAt)),
            El("transTime", Time(transaction.SucceededAt)),
            // The format has no field linking a transaction to its Z report.
            El("desc", $"Z report {Number(reportNumber)}"),
            transaction.Lines.OrderBy(l => l.Position).Select(l => Line(transaction, l)),
            new XElement(Ns + "payment",
                El("paymentType", SafTCodes.PaymentCodeFor(transaction.PaymentProvider).Code),
                El("paidAmnt", Amount(transaction.TotalAmount)),
                El("curCode", transaction.Currency),
                El("paymentRefID", transaction.PaymentId.ToString())),
            El("signature", SafTDemoProfile.Signature),
            El("keyVersion", SafTDemoProfile.KeyVersion));

    private static XElement Line(SalesTransaction transaction, SalesTransactionLine line) =>
        new(Ns + "ctLine",
            El("nr", transaction.PublicOrderNumber),
            El("lineID", Number(line.Position)),
            El("lineType", SafTCodes.SaleLine),
            El("artGroupID", SafTCodes.ArticleGroupIdFor(line.Category)),
            El("qnt", Number(line.Quantity)),
            El("lineAmntIn", Amount(line.LineTotalAmount)),
            El("lineAmntEx", Amount(line.NetAmount)),
            El("amntTp", "C"),
            El("ppu", Amount(line.UnitPriceAmount)),
            El("cashTransLineDescr", Text(line.Name)),
            new XElement(Ns + "vat",
                El("vatCode", SafTCodes.VatCodeFor(line.VatRateBps).Code),
                El("vatPerc", Percent(line.VatRateBps)),
                El("vatAmnt", Amount(line.VatAmount)),
                El("vatBasAmnt", Amount(line.NetAmount))));

    private static XElement El(string name, string value) => new(Ns + name, value);
}
