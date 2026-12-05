using Microsoft.EntityFrameworkCore;
using ReportIntelligence.Core;

namespace ReportIntelligence.Data;

public sealed class TechnicalSourceRow
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid TenantId { get; init; }
    public required string ProfileId { get; init; }
    public required string Name { get; init; }
    public TechnicalKind Kind { get; init; }
    public required string Environment { get; init; }
    public string BusinessArea { get; init; } = "";
    public string Developer { get; init; } = "";
    public bool Enabled { get; set; } = true;
}

public sealed class TechnicalResourceRow
{
    public required string Id { get; init; }
    public Guid SourceId { get; init; }
    public required string ProviderKey { get; init; }
    public required string Name { get; init; }
    public required string Scope { get; init; }
    public required string Kind { get; init; }
    public bool Selected { get; set; }
    public Guid? Current { get; set; }
}

public sealed class TechnicalSnapshotRow
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string ResourceId { get; init; }
    public required string Revision { get; init; }
    public required string Hash { get; init; }
    public DateTimeOffset Inspected { get; init; }
    public DateTimeOffset? Modified { get; init; }
    public string? Definition { get; init; }
    public required string Properties { get; init; }
    public required string References { get; init; }
    public required string Limitations { get; init; }
    public TechnicalVersion Summary() => new(Id, ResourceId, Revision, Hash, Inspected, Modified, Definition != null);
}

public sealed class TechnicalSourceReportRow
{
    public Guid SourceId { get; init; }
    public required string ReportId { get; init; }
}

public sealed class TechnicalInspectionRun
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid SourceId { get; init; }
    public DateTimeOffset At { get; init; }
    public required string Operation { get; init; }
    public required string Status { get; init; }
}

public sealed class RequestTechnicalEvidenceRow
{
    public required string RequestId { get; init; }
    public Guid SnapshotId { get; init; }
}

public sealed partial class WorkspaceDb
{
    public DbSet<TechnicalSourceRow> TechnicalSources => Set<TechnicalSourceRow>();
    public DbSet<TechnicalResourceRow> TechnicalResources => Set<TechnicalResourceRow>();
    public DbSet<TechnicalSnapshotRow> TechnicalSnapshots => Set<TechnicalSnapshotRow>();
    public DbSet<TechnicalSourceReportRow> TechnicalSourceReports => Set<TechnicalSourceReportRow>();
    public DbSet<TechnicalInspectionRun> TechnicalInspectionRuns => Set<TechnicalInspectionRun>();
    public DbSet<RequestTechnicalEvidenceRow> RequestTechnicalEvidence => Set<RequestTechnicalEvidenceRow>();

    private static void ConfigureTechnical(ModelBuilder model)
    {
        model.Entity<TechnicalSourceRow>(source =>
        {
            source.HasKey(x => x.Id);
            source.HasIndex(x => new { x.TenantId, x.ProfileId, x.Environment }).IsUnique();
            source.Property(x => x.ProfileId).HasMaxLength(80);
            source.Property(x => x.Name).HasMaxLength(160);
            source.Property(x => x.Environment).HasMaxLength(80);
            source.Property(x => x.BusinessArea).HasMaxLength(160);
            source.Property(x => x.Developer).HasMaxLength(160);
            source.Property(x => x.Enabled).IsConcurrencyToken();
        });
        model.Entity<TechnicalResourceRow>(resource =>
        {
            resource.HasKey(x => x.Id);
            resource.HasIndex(x => new { x.SourceId, x.ProviderKey }).IsUnique();
            resource.Property(x => x.Id).HasMaxLength(64).UseCollation("Latin1_General_100_BIN2");
            resource.Property(x => x.ProviderKey).HasMaxLength(400).UseCollation("Latin1_General_100_BIN2");
            resource.Property(x => x.Scope).HasMaxLength(400);
            resource.Property(x => x.Name).HasMaxLength(256);
            resource.Property(x => x.Kind).HasMaxLength(80);
            resource.Property(x => x.Current).IsConcurrencyToken();
            resource.Property(x => x.Selected).IsConcurrencyToken();
            resource.HasOne<TechnicalSourceRow>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<TechnicalSnapshotRow>(snapshot =>
        {
            snapshot.HasKey(x => x.Id);
            snapshot.HasIndex(x => new { x.ResourceId, x.Inspected });
            snapshot.Property(x => x.ResourceId).HasMaxLength(64).UseCollation("Latin1_General_100_BIN2");
            snapshot.Property(x => x.Revision).HasMaxLength(128);
            snapshot.Property(x => x.Hash).HasMaxLength(64);
            snapshot.HasOne<TechnicalResourceRow>().WithMany().HasForeignKey(x => x.ResourceId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<TechnicalSourceReportRow>(edge =>
        {
            edge.HasKey(x => new { x.SourceId, x.ReportId });
            edge.Property(x => x.ReportId).HasMaxLength(64).UseCollation("Latin1_General_100_BIN2");
            edge.HasOne<TechnicalSourceRow>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Restrict);
            edge.HasOne<RegisteredReportRow>().WithMany().HasForeignKey(x => x.ReportId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<TechnicalInspectionRun>(run =>
        {
            run.HasKey(x => x.Id);
            run.HasIndex(x => new { x.SourceId, x.At });
            run.Property(x => x.Operation).HasMaxLength(40);
            run.Property(x => x.Status).HasMaxLength(80);
            run.HasOne<TechnicalSourceRow>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<RequestTechnicalEvidenceRow>(evidence =>
        {
            evidence.HasKey(x => new { x.RequestId, x.SnapshotId });
            evidence.Property(x => x.RequestId).HasMaxLength(64);
            evidence.HasOne<TechnicalSnapshotRow>().WithMany().HasForeignKey(x => x.SnapshotId).OnDelete(DeleteBehavior.Restrict);
            evidence.HasOne<InvestigationRow>().WithMany().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
