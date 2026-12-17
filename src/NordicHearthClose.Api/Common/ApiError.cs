namespace NordicHearthClose.Api.Common;

/// <summary>Error body with a stable, machine-readable <see cref="ErrorCode"/>.</summary>
public sealed record ApiError(string ErrorCode, string Message, string? Field = null);
