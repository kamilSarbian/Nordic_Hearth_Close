using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NordicHearthClose.Api.Closing;
using NordicHearthClose.Api.Configuration;
using NordicHearthClose.Api.Data;
using NordicHearthClose.Api.Domain;

namespace NordicHearthClose.Api.SafT;

public sealed record SafTFile(string FileName, byte[] Content);

/// <summary>
/// Exports the Z reports of a date range with exactly the transactions they include. Refuses to
/// produce a file whose transactions disagree with the stored, immutable snapshots.
/// </summary>
public sealed class SafTExporter(CloseDbContext db, IOptions<SafTOptions> options, TimeProvider timeProvider)
{
    /// <summary>The file, or null when no day in the range is closed.</summary>
    /// <exception cref="SafTExportException">The data is inconsistent or cannot be mapped.</exception>
    public async Task<SafTFile?> ExportAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        // Reports first: a close commits together with its transactions' report numbers and
        // neither changes afterwards, so reading the transactions second cannot miss any.
        var closes = await db.BusinessDayCloses
            .AsNoTracking()
            .Where(c => c.BusinessDate >= from && c.BusinessDate <= to)
            .OrderBy(c => c.ReportNumber)
            .ToListAsync(cancellationToken);
        if (closes.Count == 0)
        {
            return null;
        }

        var numbers = closes.Select(c => c.ReportNumber).ToList();
        var transactions = (await db.SalesTransactions
                .AsNoTracking()
                .Include(t => t.Lines)
                .Where(t => t.ZReportNumber != null && numbers.Contains(t.ZReportNumber.Value))
                .OrderBy(t => t.SucceededAt)
                .ThenBy(t => t.Id)
                .ToListAsync(cancellationToken))
            .ToLookup(t => t.ZReportNumber!.Value);

        // Grand totals accumulate from report 1, also when the range starts later.
        var lastNumber = numbers[^1];
        var grossByReport = await db.BusinessDayCloses
            .Where(c => c.ReportNumber <= lastNumber)
            .Select(c => new { c.ReportNumber, c.GrossTotal })
            .ToListAsync(cancellationToken);

        var reports = closes
            .Select(close =>
            {
                var included = transactions[close.ReportNumber].ToList();
                return new SafTReport(
                    VerifiedSnapshot(close, included),
                    included,
                    grossByReport.Where(g => g.ReportNumber <= close.ReportNumber).Sum(g => g.GrossTotal));
            })
            .ToList();

        var createdAt = timeProvider.GetUtcNow();
        var document = SafTCashRegisterBuilder.Build(from, to, createdAt, reports, options.Value);
        var problems = SafTCodeValidator.Validate(document);
        if (problems.Count > 0)
        {
            throw new SafTExportException("Undefined codes in the file: " + string.Join(" ", problems));
        }

        var timestamp = SafTFormat.Oslo(createdAt).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        return new SafTFile($"SAF-T Cash Register_{SafTDemoProfile.CompanyIdent}_{timestamp}.xml", Write(document));
    }

    /// <summary>Recomputes the report from its transactions and requires the stored snapshot to match.</summary>
    private static ZReport VerifiedSnapshot(BusinessDayClose close, IReadOnlyList<SalesTransaction> transactions)
    {
        var name = string.Create(CultureInfo.InvariantCulture, $"Z report {close.ReportNumber}");
        try
        {
            var snapshot = JsonSerializer.Deserialize<ZReport>(close.ReportJson, ZReportJson.Options);
            if (snapshot is not { SchemaVersion: ZReportJson.SchemaVersion })
            {
                throw new SafTExportException($"{name}: unsupported snapshot schema_version.");
            }

            if (transactions.Any(t => t.Lines.Sum(l => l.LineTotalAmount) != t.TotalAmount))
            {
                throw new SafTExportException($"{name}: the lines of a transaction do not sum to its total.");
            }

            var recomputed = ZReportBuilder.Build(
                close.BusinessDate,
                close.ReportNumber,
                close.ClosedAt,
                transactions
                    .Select(t => new ReportTransaction(
                        t.BusinessDate,
                        t.OrderType,
                        t.PaymentProvider,
                        t.TotalAmount,
                        t.Lines
                            .Select(l => new ReportLine(l.Category, l.Quantity, l.LineTotalAmount, l.VatRateBps, l.VatAmount, l.NetAmount))
                            .ToList()))
                    .ToList());

            // The serialized comparison covers every total and breakdown, list contents included.
            if (ZReportJson.Serialize(snapshot) != ZReportJson.Serialize(recomputed)
                || close.TransactionCount != snapshot.TransactionCount
                || close.GrossTotal != snapshot.GrossTotal)
            {
                throw new SafTExportException($"{name}: the stored snapshot does not match its transactions.");
            }

            return snapshot;
        }
        catch (Exception exception) when (exception is ZReportInvariantException or JsonException)
        {
            throw new SafTExportException($"{name}: {exception.Message}", exception);
        }
    }

    private static byte[] Write(XDocument document)
    {
        using var stream = new MemoryStream();
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = true,
            NewLineChars = "\n",
        };
        using (var writer = XmlWriter.Create(stream, settings))
        {
            document.Save(writer);
        }

        return stream.ToArray();
    }
}
