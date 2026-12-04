namespace ReportIntelligence.Application;

public sealed record WorkspaceSubject(Guid TenantId, Guid ObjectId);

public interface IWorkspaceIdentity
{
    WorkspaceSubject? Subject { get; }
}

public interface IReportAccess
{
    Task<IReadOnlySet<string>> ReportIdsAsync(CancellationToken cancellationToken);
    Task<bool> CanReadReportAsync(string id, CancellationToken cancellationToken);
}