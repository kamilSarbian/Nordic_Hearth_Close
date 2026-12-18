using System.Security.Cryptography;
using System.Xml;
using System.Xml.Schema;
using Microsoft.Extensions.Options;
using NordicHearthClose.Api.Configuration;

namespace NordicHearthClose.Api.SafT;

/// <summary>Where the official schema comes from, and the only content that is accepted.</summary>
public sealed record XsdSource(string Url, string Sha256)
{
    /// <summary>Pinned commit of Skatteetaten/saf-t. Downloaded, never copied here: no license allows it.</summary>
    public static readonly XsdSource Official = new(
        "https://raw.githubusercontent.com/Skatteetaten/saf-t/24088a0ce3d9359c4117aed5eefbdc590bec07d9/"
            + "Norwegian_SAF-T_Cash_Register_Schema_v_1.00.xsd",
        "b89e2f153d4b1665de02923f6cd4b757cf681a3c77b5427f386328ead7893837");
}

/// <summary>Result of checking a file against the official XSD. Structure only, not an approval.</summary>
public static class XsdValidation
{
    public const string Valid = "valid";
    public const string Invalid = "invalid";
    public const string Unavailable = "unavailable";
}

/// <summary>
/// Downloads the XSD in the background after startup and retries until it has it. Without it the
/// API works as usual and reports "unavailable". Runs only when the demo, its one user, is on.
/// </summary>
public sealed class CashRegisterXsd(
    IHttpClientFactory httpClientFactory,
    XsdSource source,
    IOptions<DemoOptions> demo,
    TimeProvider timeProvider,
    ILogger<CashRegisterXsd> logger) : BackgroundService
{
    public const string HttpClientName = "saf-t-xsd";

    public static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(5);

    private readonly Lock _validation = new();
    private volatile XmlSchemaSet? _schemas;
    private int _failedAttempts;

    public bool IsAvailable => _schemas is not null;

    /// <summary>Failed attempts whose retry timer already exists. Lets tests wait deterministically.</summary>
    public int FailedAttempts => Volatile.Read(ref _failedAttempts);

    /// <summary>One of the <see cref="XsdValidation"/> values.</summary>
    public string Validate(byte[] xml)
    {
        if (_schemas is not { } schemas)
        {
            return XsdValidation.Unavailable;
        }

        var problems = new List<string>();
        var settings = SafeSettings();
        settings.ValidationType = ValidationType.Schema;
        settings.Schemas = schemas;
        // Without this, a document in an unknown namespace would silently pass.
        settings.ValidationFlags |= XmlSchemaValidationFlags.ReportValidationWarnings;
        settings.ValidationEventHandler += (_, e) => problems.Add($"{e.Severity} line {e.Exception.LineNumber}: {e.Message}");

        // XmlSchemaSet does not promise thread safety.
        lock (_validation)
        {
            using var reader = XmlReader.Create(new MemoryStream(xml), settings);
            while (reader.Read())
            {
            }
        }

        if (problems.Count == 0)
        {
            return XsdValidation.Valid;
        }

        logger.LogError("A generated SAF-T file does not match the XSD: {Problems}", string.Join(" ", problems.Take(5)));
        return XsdValidation.Invalid;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (demo.Value.Enabled != true)
        {
            return;
        }

        try
        {
            while (!await TryLoadAsync(stoppingToken))
            {
                var retry = Task.Delay(RetryDelay, timeProvider, stoppingToken);
                Interlocked.Increment(ref _failedAttempts);
                await retry;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host shutdown.
        }
    }

    private async Task<bool> TryLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var http = httpClientFactory.CreateClient(HttpClientName);
            var content = await http.GetByteArrayAsync(source.Url, cancellationToken);
            var actual = Convert.ToHexStringLower(SHA256.HashData(content));
            if (actual != source.Sha256)
            {
                logger.LogWarning("The SAF-T XSD has SHA-256 {Actual}, expected {Expected}; it was not used", actual, source.Sha256);
                return false;
            }

            var schemas = new XmlSchemaSet { XmlResolver = null };
            using var reader = XmlReader.Create(new MemoryStream(content), SafeSettings());
            schemas.Add(null, reader);
            schemas.Compile();
            _schemas = schemas;
            logger.LogInformation("SAF-T XSD loaded; demo exports are validated");
            return true;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The API does not depend on GitHub: log it and try again later.
            logger.LogWarning("The SAF-T XSD could not be loaded: {Reason}", exception.Message);
            return false;
        }
    }

    private static XmlReaderSettings SafeSettings() =>
        new() { XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit };
}
