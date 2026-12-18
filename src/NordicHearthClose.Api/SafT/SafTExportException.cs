namespace NordicHearthClose.Api.SafT;

/// <summary>The data cannot be exported as a consistent file, so no file is produced.</summary>
public sealed class SafTExportException(string message, Exception? innerException = null)
    : Exception(message, innerException);
