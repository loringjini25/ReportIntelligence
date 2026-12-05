namespace ReportIntelligence.Reporting;

public enum ValidationOperation { Count, DateRangeCount, NullCount, DuplicateGroups, Sum }

public sealed class ApprovedValidation
{
    public string Id { get; init; } = "";
    public string Schema { get; init; } = "";
    public string Table { get; init; } = "";
    public string? Column { get; init; }
    public ValidationOperation Operation { get; init; }
}

public sealed class ValidationProfile
{
    public bool Enabled { get; init; }
    public string User { get; init; } = "";
    public string SecretVariable { get; init; } = "";
    public ApprovedValidation[] Operations { get; init; } = [];
}

public interface IApprovedValidationProvider
{
    Task<string> ReadAsync(TechnicalProfile source, ApprovedValidation operation, DateOnly? from, DateOnly? to, CancellationToken token);
}
