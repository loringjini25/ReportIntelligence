using Microsoft.EntityFrameworkCore;
using ReportIntelligence.Core;

namespace ReportIntelligence.Data;

public sealed class ReportSource
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid TenantId { get; init; }
    public required string Name { get; set; }
    public SourceKind Kind { get; init; }
    public required string RootId { get; init; }
    public required string Location { get; init; }
    public required string Environment { get; set; }
    public string BusinessArea { get; set; } = "";
    public string Developer { get; set; } = "";
    public string ConversationsJson { get; set; } = "[]";
    public bool Recursive { get; set; }
    public bool Enabled { get; set; } = true;
}
public sealed class ReportSourceGrant
{
    public Guid SourceId { get; init; }
    public Guid TenantId { get; init; }
    public Guid ObjectId { get; init; }
}
public sealed class RegisteredReportRow
{
    public required string Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid SourceId { get; init; }
    public required string Name { get; set; }
    public ReportFormat Format { get; init; }
    public required string RelativePath { get; init; }
    public string AliasesJson { get; set; } = "[]";
    public string Description { get; set; } = "";
    public string? SemanticModel { get; set; }
    public string? Workspace { get; set; }
    public string? Server { get; set; }
    public string? DefinitionImport { get; set; }
    public string? DesktopConnectionId { get; set; }
    public Guid? CurrentSnapshotId { get; set; }
    public DateTimeOffset? SourceModified { get; set; }
}
public sealed class ReportSnapshot
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid TenantId { get; init; }
    public required string ReportId { get; init; }
    public required string Version { get; init; }
    public required string Hash { get; init; }
    public string? Revision { get; init; }
    public DateTimeOffset InspectedAt { get; init; }
    public required string Provider { get; init; }
    public required string SchemaVersion { get; init; }
    public required string EvidenceJson { get; init; }
    public SnapshotInfo Info() => new(Id, ReportId, Version, Hash, Revision, InspectedAt, Provider, SchemaVersion);
}
public sealed class ReportInspectionRun
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string ReportId { get; init; }
    public DateTimeOffset Started { get; init; }
    public Guid? SnapshotId { get; set; }
    public required string Outcome { get; set; }
}
public sealed class RequestComponentAssociation
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string RequestId { get; init; }
    public required string ReportId { get; init; }
    public Guid SnapshotId { get; init; }
    public required string ComponentId { get; init; }
    public required string Reason { get; init; }
}

public sealed partial class WorkspaceDb
{
    public DbSet<ReportSource> ReportSources => Set<ReportSource>();
    public DbSet<ReportSourceGrant> ReportSourceGrants => Set<ReportSourceGrant>();
    public DbSet<RegisteredReportRow> RegisteredReports => Set<RegisteredReportRow>();
    public DbSet<ReportSnapshot> ReportSnapshots => Set<ReportSnapshot>();
    public DbSet<ReportInspectionRun> ReportInspectionRuns => Set<ReportInspectionRun>();
    public DbSet<RequestComponentAssociation> RequestComponentAssociations => Set<RequestComponentAssociation>();
    private static void ConfigureReporting(ModelBuilder b)
    {
        b.Entity<ReportSource>(x =>
        {
            x.HasKey(y => y.Id); x.Property(y => y.Name).HasMaxLength(160); x.Property(y => y.RootId).HasMaxLength(64);
            x.Property(y => y.Location).HasMaxLength(1024); x.Property(y => y.Environment).HasMaxLength(64);
            x.Property(y => y.BusinessArea).HasMaxLength(160); x.Property(y => y.Developer).HasMaxLength(160);
        });
        b.Entity<ReportSourceGrant>(x =>
        {
            x.HasKey(y => new { y.SourceId, y.TenantId, y.ObjectId });
            x.HasOne<ReportSource>().WithMany().HasForeignKey(y => y.SourceId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<RegisteredReportRow>(x =>
        {
            x.HasKey(y => y.Id); x.Property(y => y.Id).HasMaxLength(64).UseCollation("Latin1_General_100_BIN2");
            x.HasIndex(y => new { y.SourceId, y.RelativePath }).IsUnique(); x.Property(y => y.RelativePath).HasMaxLength(400);
            x.Property(y => y.Name).HasMaxLength(160); x.Property(y => y.Description).HasMaxLength(1200);
            x.Property(y => y.SemanticModel).HasMaxLength(256); x.Property(y => y.Workspace).HasMaxLength(256); x.Property(y => y.Server).HasMaxLength(256);
            x.Property(y => y.DefinitionImport).HasMaxLength(400); x.Property(y => y.DesktopConnectionId).HasMaxLength(64);
            x.Property(y => y.CurrentSnapshotId).IsConcurrencyToken();
            x.HasOne<ReportSource>().WithMany().HasForeignKey(y => y.SourceId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<ReportSnapshot>(x =>
        {
            x.HasKey(y => y.Id); x.HasIndex(y => new { y.ReportId, y.InspectedAt });
            x.Property(y => y.ReportId).HasMaxLength(64); x.Property(y => y.Version).HasMaxLength(64);
            x.Property(y => y.Hash).HasMaxLength(64); x.Property(y => y.Revision).HasMaxLength(128);
            x.Property(y => y.Provider).HasMaxLength(128); x.Property(y => y.SchemaVersion).HasMaxLength(512);
            x.HasOne<RegisteredReportRow>().WithMany().HasForeignKey(y => y.ReportId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<ReportInspectionRun>(x => { x.HasKey(y => y.Id); x.Property(y => y.ReportId).HasMaxLength(64); x.Property(y => y.Outcome).HasMaxLength(160); });
        b.Entity<RequestComponentAssociation>(x =>
        {
            x.HasKey(y => y.Id); x.Property(y => y.RequestId).HasMaxLength(64); x.Property(y => y.ReportId).HasMaxLength(64);
            x.Property(y => y.ComponentId).HasMaxLength(64); x.Property(y => y.Reason).HasMaxLength(320);
            x.HasOne<ReportSnapshot>().WithMany().HasForeignKey(y => y.SnapshotId).OnDelete(DeleteBehavior.Restrict);
        });
    }
    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        CheckImmutableSnapshots();
        return base.SaveChangesAsync(cancellationToken);
    }
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        CheckImmutableSnapshots(); return base.SaveChanges(acceptAllChangesOnSuccess);
    }
    private void CheckImmutableSnapshots()
    {
        if (ChangeTracker.Entries<ReportSnapshot>().Any(x => x.State is EntityState.Modified or EntityState.Deleted)
            || ChangeTracker.Entries<TechnicalSnapshotRow>().Any(x => x.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Inspection snapshots are immutable.");
    }
}
