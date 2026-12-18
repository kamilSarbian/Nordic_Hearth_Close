using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NordicHearthClose.Api.SafT;
using NordicHearthClose.Tests.Infrastructure;
using static NordicHearthClose.Tests.Infrastructure.WebhookRequests;

namespace NordicHearthClose.Tests;

/// <summary>Content and HTTP behavior of the SAF-T export. No network needed.</summary>
[Collection(PostgresCollection.Name)]
public sealed partial class SafTExportTests(PostgresFixture database) : IAsyncLifetime
{
    private SafTHost _host = null!;

    public async Task InitializeAsync()
    {
        await database.ResetAsync();
        _host = new SafTHost(database.ConnectionString);
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task File_says_it_is_an_unsigned_fictitious_demo()
    {
        await _host.Sell("2026-12-10T12:00:00+01:00");
        await _host.Sell("2026-12-10T13:00:00+01:00");
        await _host.Close("2026-12-10");

        var xml = await _host.ExportXml("2026-12-10", "2026-12-10");

        Assert.Equal(
            "Unsigned portfolio demo. Fictitious company. Not a cash register system. Not for submission.",
            xml.Value("headerComment"));
        Assert.Equal(["", ""], xml.All("signature").Select(e => e.Value));
        Assert.Equal(["DEMO-UNSIGNED", "DEMO-UNSIGNED"], xml.All("keyVersion").Select(e => e.Value));
        var company = Assert.Single(xml.All("company"));
        Assert.Equal("999999999", company.Child("companyIdent"));
        Assert.Equal("Nordic Hearth (DEMO, fictitious)", company.Child("companyName"));
        Assert.Equal("NHC-DEMO-1", Assert.Single(xml.All("cashregister")).Child("registerID"));
    }

    [Fact]
    public async Task Header_and_file_name_use_the_requested_range_and_Oslo_time()
    {
        await _host.Sell("2026-12-10T12:00:00+01:00");
        await _host.Close("2026-12-10");

        var response = await _host.Get("2026-12-09", "2026-12-12");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/xml; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        var disposition = response.Content.Headers.ContentDisposition!;
        Assert.Equal("attachment", disposition.DispositionType);
        Assert.Equal("SAF-T Cash Register_999999999_20261220133045.xml", disposition.FileName?.Trim('"'));

        var header = Assert.Single(XDocument.Load(await response.Content.ReadAsStreamAsync()).All("header"));
        Assert.Equal("2026", header.Child("fiscalYear"));
        Assert.Equal("2026-12-09", header.Child("startDate"));
        Assert.Equal("2026-12-12", header.Child("endDate"));
        Assert.Equal("NOK", header.Child("curCode"));
        Assert.Equal("2026-12-20", header.Child("dateCreated"));
        Assert.Equal("13:30:45", header.Child("timeCreated"));
        Assert.Equal("1.0", header.Child("auditfileVersion"));
    }

    [Fact]
    public async Task Transaction_carries_amounts_vat_payment_and_Oslo_time()
    {
        var order = await _host.Sell(
            "2026-12-10T22:15:30Z", "takeaway", "stripe_test", ("Burgers", 2, 10900), ("Drinks", 1, 5900));
        await _host.Close("2026-12-10");

        var transaction = Assert.Single((await _host.ExportXml("2026-12-10", "2026-12-10")).All("cashtransaction"));

        Assert.Equal(order, transaction.Child("nr"));
        Assert.Equal(order, transaction.Child("transID"));
        Assert.Equal("CASHSAL", transaction.Child("transType"));
        Assert.Equal("277.00", transaction.Child("transAmntIn"));
        // 218.00 at 15 %: VAT 28.43, net 189.57. 59.00 at 15 %: VAT 7.70, net 51.30.
        Assert.Equal("240.87", transaction.Child("transAmntEx"));
        Assert.Equal("C", transaction.Child("amntTp"));
        Assert.Equal("2026-12-10", transaction.Child("transDate"));
        Assert.Equal("23:15:30", transaction.Child("transTime"));

        var line = transaction.All("ctLine")[0];
        Assert.Equal("SAL", line.Child("lineType"));
        Assert.Equal("AG-Burgers", line.Child("artGroupID"));
        Assert.Equal("2", line.Child("qnt"));
        Assert.Equal("109.00", line.Child("ppu"));
        Assert.Equal("Burgers item 1", line.Child("cashTransLineDescr"));
        Assert.Equal("218.00", line.Child("lineAmntIn"));
        Assert.Equal("189.57", line.Child("lineAmntEx"));
        var vat = Assert.Single(line.All("vat"));
        Assert.Equal(
            ("15", "15.00", "28.43", "189.57"),
            (vat.Child("vatCode"), vat.Child("vatPerc"), vat.Child("vatAmnt"), vat.Child("vatBasAmnt")));

        var payment = Assert.Single(transaction.All("payment"));
        Assert.Equal("STRIPETEST", payment.Child("paymentType"));
        Assert.Equal("277.00", payment.Child("paidAmnt"));
    }

    [Fact]
    public async Task Codes_map_to_the_official_lists()
    {
        await _host.Sell("2026-12-10T12:00:00+01:00", "dine_in", "demo", ("Burgers", 1, 10000), ("drinks", 1, 5000), ("Merchandise", 1, 5000));
        await _host.Close("2026-12-10");

        var xml = await _host.ExportXml("2026-12-10", "2026-12-10");

        Assert.Equal(
            [
                ("04", "AG-Burgers", "04006"),
                ("04", "AG-Merchandise", "04999"),
                ("04", "AG-drinks", "04011"),
                ("05", "SAL", null),
                ("11", "CASHSAL", "11001"),
                ("12", "DEMO", "12999"),
                ("12", "STRIPETEST", "12003"),
                ("13", "ZREP", "13009"),
            ],
            xml.All("basic").Select(b => (b.Child("basicType")!, b.Child("basicID")!, b.Child("predefinedBasicID"))));
        Assert.Equal(
            [("15", "31"), ("25", "3")],
            xml.All("vatCodeDetail").Select(v => (v.Child("vatCode")!, v.Child("standardVatCode")!)));
    }

    [Fact]
    public async Task Z_report_counts_transactions_and_reports_net_vat_base()
    {
        // Two transactions with burgers (5 pieces in 3 lines), one with a drink.
        await _host.Sell("2026-12-10T12:00:00+01:00", "dine_in", "demo", ("Burgers", 2, 10000), ("Burgers", 1, 10000), ("Drinks", 1, 5000));
        await _host.Sell("2026-12-10T13:00:00+01:00", "takeaway", "stripe_test", ("Burgers", 2, 10000));
        await _host.Close("2026-12-10");

        var report = Assert.Single((await _host.ExportXml("2026-12-10", "2026-12-10")).All("eventReport"));

        Assert.Equal("1", report.Child("reportID"));
        Assert.Equal("Z report", report.Child("reportType"));
        Assert.Equal("550.00", report.Value("totalCashSaleAmnt"));
        Assert.Equal(
            [("AG-Burgers", "2", "500.00"), ("AG-Drinks", "1", "50.00")],
            report.All("reportArtGroup").Select(g => (g.Child("artGroupID")!, g.Child("artGroupNum")!, g.Child("artGroupAmnt")!)));
        Assert.Equal(
            [("DEMO", "1", "350.00"), ("STRIPETEST", "1", "200.00")],
            report.All("reportPayment").Select(p => (p.Child("paymentType")!, p.Child("paymentNum")!, p.Child("paymentAmnt")!)));
        Assert.Equal(
            [("15", "15.00", "173.91", "26.09"), ("25", "25.00", "280.00", "70.00")],
            report.All("reportCashSaleVat").Select(v =>
                (v.Child("vatCode")!, v.Child("vatPerc")!, v.Child("cashSaleAmnt")!, v.Child("vatAmnt")!)));
        Assert.Equal("0", report.Child("reportReceiptNum"));
        Assert.Equal(
            ["None", "None", "None"],
            new[] { report.Value("corrLineType"), report.Value("priceInquiryGroup"), report.Value("otherCorrType") });
    }

    [Fact]
    public async Task Z_report_event_names_the_report_and_its_business_date()
    {
        await _host.Sell("2026-12-10T12:00:00+01:00");
        await _host.Close("2026-12-10");
        await _host.Close("2026-12-11");

        var xml = await _host.ExportXml("2026-12-10", "2026-12-11");

        // Closed later than the business date, so eventDate alone does not tell the day.
        Assert.Equal(
            [("2026-12-20", "Z report 1, business date 2026-12-10"), ("2026-12-20", "Z report 2, business date 2026-12-11")],
            xml.All("event").Select(e => (e.Child("eventDate")!, e.Child("eventText")!)));
    }

    /// <summary>Rows from before the webhook rejected such text: the export refuses, it does not alter.</summary>
    [Theory]
    [InlineData("UPDATE sales_transaction_lines SET name = 'Bell' || chr(7)")]
    [InlineData("UPDATE sales_transaction_lines SET category = 'Bell' || chr(7)")]
    [InlineData("UPDATE sales_transaction_lines SET name = 'Delete' || chr(127)")]
    public async Task Stored_text_with_control_characters_returns_500_and_no_file(string legacyData)
    {
        await _host.Sell("2026-12-10T12:00:00+01:00");
        await using (var db = database.CreateDbContext())
        {
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync(legacyData));
        }

        await _host.Close("2026-12-10");

        var response = await _host.Get("2026-12-10", "2026-12-10");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("export_inconsistent", (await response.ReadJsonAsync()).GetProperty("error_code").GetString());
        var error = Assert.Single(_host.Factory.Logs.Entries, e => e.Level == LogLevel.Error);
        Assert.Contains("characters that are not allowed", error.Exception);
    }

    [Fact]
    public async Task Grand_total_accumulates_over_reports_also_before_the_range()
    {
        await _host.Sell("2026-12-10T12:00:00+01:00", lines: ("Burgers", 1, 10000));
        await _host.Close("2026-12-10");
        await _host.Sell("2026-12-11T12:00:00+01:00", lines: ("Burgers", 1, 20050));
        await _host.Close("2026-12-11");
        await _host.Sell("2026-12-12T12:00:00+01:00", lines: ("Burgers", 1, 30001));
        await _host.Close("2026-12-12");

        var all = await _host.ExportXml("2026-12-10", "2026-12-12");
        Assert.Equal(["100.00", "200.50", "300.01"], all.All("totalCashSaleAmnt").Select(e => e.Value));
        Assert.Equal(["100.00", "300.50", "600.51"], all.All("reportGrandTotalSales").Select(e => e.Value));
        Assert.Equal(["100.00", "300.50", "600.51"], all.All("reportGrandTotalSalesNet").Select(e => e.Value));
        Assert.Equal(["0.00", "0.00", "0.00"], all.All("reportGrandTotalReturn").Select(e => e.Value));

        var last = await _host.ExportXml("2026-12-12", "2026-12-12");
        Assert.Equal("600.51", last.Value("reportGrandTotalSales"));
    }

    [Fact]
    public async Task Late_transaction_appears_once_with_the_report_that_included_it()
    {
        var onTime = await _host.Sell("2026-12-10T12:00:00+01:00");
        await _host.Close("2026-12-10");
        var late = await _host.Sell("2026-12-10T21:00:00+01:00");
        var next = await _host.Sell("2026-12-11T12:00:00+01:00");
        await _host.Close("2026-12-11");
        var open = await _host.Sell("2026-12-12T12:00:00+01:00");

        (string, string, string)[] first = [(onTime, "2026-12-10", "Z report 1")];
        (string, string, string)[] second = [(late, "2026-12-10", "Z report 2"), (next, "2026-12-11", "Z report 2")];

        Assert.Equal(first, Transactions(await _host.ExportXml("2026-12-10", "2026-12-10")));
        Assert.Equal(second, Transactions(await _host.ExportXml("2026-12-11", "2026-12-11")));
        var all = Transactions(await _host.ExportXml("2026-12-10", "2026-12-12"));
        Assert.Equal([.. first, .. second], all);
        Assert.DoesNotContain(all, t => t.Item1 == open);

        static (string, string, string)[] Transactions(XDocument xml) =>
            xml.All("cashtransaction").Select(t => (t.Child("transID")!, t.Child("transDate")!, t.Child("desc")!)).ToArray();
    }

    [Fact]
    public async Task Every_amount_and_percentage_has_exactly_two_decimals()
    {
        await _host.Sell("2026-12-10T12:00:00+01:00", "dine_in", "demo", ("Burgers", 1, 10000), ("Drinks", 3, 5), ("Desserts", 1, 12345678));
        await _host.Sell("2026-12-10T13:00:00+01:00", "takeaway", "stripe_test", ("Burgers", 1, 10010));
        await _host.Close("2026-12-10");

        var xml = await _host.ExportXml("2026-12-10", "2026-12-10");

        var values = xml.Descendants()
            .Where(e => !e.HasElements && AmountElement().IsMatch(e.Name.LocalName))
            .ToList();
        Assert.True(values.Count > 50, $"Only {values.Count} amounts found.");
        Assert.All(values, e => Assert.Matches(@"^\d+\.\d\d$", e.Value));
    }

    [Theory]
    [InlineData("", "invalid_date", "from")]
    [InlineData("?from=2026-12-10", "invalid_date", "to")]
    [InlineData("?from=10.12.2026&to=2026-12-10", "invalid_date", "from")]
    [InlineData("?from=2026-12-10&to=2026-12-32", "invalid_date", "to")]
    [InlineData("?from=2026-12-11&to=2026-12-10", "invalid_date_range", "from")]
    [InlineData("?from=2026-12-01&to=2027-01-01", "date_range_too_long", "to")] // 32 days
    [InlineData("?from=2026-12-31&to=2027-01-01", "range_crosses_fiscal_year", "to")]
    public async Task Bad_range_returns_400(string query, string errorCode, string field)
    {
        var response = await _host.Client.GetAsync("/api/saf-t/cash-register" + query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.ReadJsonAsync();
        Assert.Equal(errorCode, body.GetProperty("error_code").GetString());
        Assert.Equal(field, body.GetProperty("field").GetString());
    }

    [Fact]
    public async Task Range_of_31_days_without_a_closed_day_returns_422()
    {
        // Open sales do not count: only closed days are exported.
        await _host.Sell("2026-12-10T12:00:00+01:00");

        var response = await _host.Get("2026-12-01", "2026-12-31");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("no_closed_days_in_range", (await response.ReadJsonAsync()).GetProperty("error_code").GetString());
    }

    [Theory]
    [InlineData("UPDATE sales_transactions SET z_report_number = NULL WHERE order_type = 'takeaway'")]
    [InlineData("UPDATE sales_transactions SET payment_provider = 'stripe_test' WHERE order_type = 'takeaway'")]
    [InlineData("UPDATE sales_transaction_lines SET category = 'Desserts'")]
    [InlineData("UPDATE sales_transaction_lines SET vat_amount = vat_amount - 1, net_amount = net_amount + 1")]
    [InlineData("UPDATE sales_transactions SET total_amount = total_amount + 1")]
    public async Task Transactions_that_disagree_with_the_snapshot_return_500_and_no_file(string tampering)
    {
        await _host.Sell("2026-12-10T12:00:00+01:00", "dine_in");
        await _host.Sell("2026-12-10T13:00:00+01:00", "takeaway");
        await _host.Close("2026-12-10");
        await using (var db = database.CreateDbContext())
        {
            Assert.True(await db.Database.ExecuteSqlRawAsync(tampering) > 0);
        }

        var response = await _host.Get("2026-12-10", "2026-12-10");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Null(response.Content.Headers.ContentDisposition);
        Assert.Equal("export_inconsistent", (await response.ReadJsonAsync()).GetProperty("error_code").GetString());
        var error = Assert.Single(_host.Factory.Logs.Entries, e => e.Level == LogLevel.Error);
        Assert.Contains("Z report 1:", error.Exception);
    }

    [Theory]
    [InlineData("eventType")]
    [InlineData("paymentType")]
    [InlineData("artGroupID")]
    [InlineData("transType")]
    [InlineData("lineType")]
    [InlineData("vatCode")]
    public async Task Code_check_rejects_a_file_with_an_undefined_code(string element)
    {
        await _host.Sell("2026-12-10T12:00:00+01:00");
        await _host.Close("2026-12-10");
        var xml = await _host.ExportXml("2026-12-10", "2026-12-10");
        Assert.Empty(SafTCodeValidator.Validate(xml));

        // The last occurrence is always a use inside location, never the definition.
        xml.All(element)[^1].Value = "BROKEN";

        Assert.StartsWith($"{element} 'BROKEN' is not defined", Assert.Single(SafTCodeValidator.Validate(xml)));
    }

    [Fact]
    public async Task Code_check_rejects_a_code_defined_under_another_basic_type_and_duplicates()
    {
        await _host.Sell("2026-12-10T12:00:00+01:00");
        await _host.Close("2026-12-10");

        var wrongType = await _host.ExportXml("2026-12-10", "2026-12-10");
        Assert.Single(wrongType.All("transType")).Value = "SAL";
        Assert.Equal(["transType 'SAL' is not defined in basics with basicType 11."], SafTCodeValidator.Validate(wrongType));

        var duplicate = await _host.ExportXml("2026-12-10", "2026-12-10");
        var basic = duplicate.All("basic")[0];
        basic.AddAfterSelf(new XElement(basic));
        Assert.Equal(["basicID 'AG-Burgers' is defined more than once."], SafTCodeValidator.Validate(duplicate));
    }

    [GeneratedRegex("(Amnt|AmntIn|AmntEx|vatPerc|ppu|ChangeFloat|GrandTotal.*)$")]
    private static partial Regex AmountElement();
}
