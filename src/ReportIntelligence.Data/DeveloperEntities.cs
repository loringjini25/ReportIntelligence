using Microsoft.EntityFrameworkCore;
using ReportIntelligence.Core;

namespace ReportIntelligence.Data;

internal sealed class DeveloperTaskRow
{
    public Guid RunId { get; init; }
    public required string ChangeId { get; init; }
    public int Revision { get; set; }
    public WorkStatus Status { get; set; }
    public WorkPriority? Priority { get; set; }
    public int Order { get; set; }
    public string? Developer { get; set; }
    public DateOnly? Due { get; set; }
}

internal sealed class DeveloperEventRow
{
    public Guid RunId { get; init; }
    public int Sequence { get; init; }
    public required string TargetId { get; init; }
    public string Kind { get; init; } = "";
    public required string Payload { get; init; }
    public DateTimeOffset At { get; init; }
}

internal sealed class RegressionRow
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid Tenant { get; init; }
    public required string ReportId { get; init; }
    public string? Component { get; init; }
    public required string Payload { get; init; }
    public DateTimeOffset Created { get; init; }
}

internal sealed class KnowledgeRow
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid Series { get; init; }
    public Guid Tenant { get; init; }
    public int Version { get; init; }
    public required string Title { get; init; }
    public required string Format { get; init; }
    public required string ReportId { get; init; }
    public Guid? Rule { get; init; }
    public Guid? Investigation { get; init; }
    public required string Fingerprint { get; init; }
    public bool Incomplete { get; init; }
    public Guid Owner { get; init; }
    public DateTimeOffset Created { get; init; }
    public required string Text { get; init; }
    public KnowledgeDocumentInfo Info() => new(Id, Series, Version, Title, Format, ReportId, Rule, Investigation, Fingerprint,
        Incomplete, Owner.ToString("D"), Created);
}

internal sealed class SummaryScheduleRow
{
    public Guid Tenant { get; init; }
    public Guid Owner { get; init; }
    public bool Weekly { get; init; }
    public required string Zone { get; set; }
    public required TimeOnly Time { get; set; }
    public bool Enabled { get; set; }
    public DateTimeOffset? Next { get; set; }
    public Guid? Lease { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
    public int Revision { get; set; }
}

internal sealed class SummaryRow
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid Tenant { get; init; }
    public Guid Owner { get; init; }
    public bool Weekly { get; init; }
    public DateOnly ScheduledDate { get; init; }
    public DateTimeOffset At { get; init; }
    public required string Zone { get; init; }
    public required string Digest { get; init; }
    public required string Payload { get; init; }
    public required string Resources { get; init; }
}

internal sealed class ExportRow
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid Tenant { get; init; }
    public Guid Owner { get; init; }
    public Guid? RunId { get; init; }
    public required string Selection { get; init; }
    public required string Format { get; init; }
    public required string Digest { get; init; }
    public byte[]? Contents { get; set; }
    public DateTimeOffset Created { get; init; }
    public DateTimeOffset Expires { get; init; }
    public DateTimeOffset? Accessed { get; set; }
    public DateTimeOffset? Deleted { get; set; }
}

public sealed partial class WorkspaceDb
{
    internal DbSet<DeveloperTaskRow> DeveloperTasks => Set<DeveloperTaskRow>();
    internal DbSet<DeveloperEventRow> DeveloperEvents => Set<DeveloperEventRow>();
    internal DbSet<RegressionRow> RegressionDefinitions => Set<RegressionRow>();
    internal DbSet<KnowledgeRow> KnowledgeDocuments => Set<KnowledgeRow>();
    internal DbSet<SummaryScheduleRow> SummarySchedules => Set<SummaryScheduleRow>();
    internal DbSet<SummaryRow> DeveloperSummaries => Set<SummaryRow>();
    internal DbSet<ExportRow> DeveloperExports => Set<ExportRow>();

    private static void ConfigureDeveloper(ModelBuilder model)
    {
        var task = model.Entity<DeveloperTaskRow>();
        task.HasKey(x => new { x.RunId, x.ChangeId });
        task.Property(x => x.ChangeId).HasMaxLength(32);
        task.Property(x => x.Revision).IsConcurrencyToken();
        task.HasOne<AiRunRow>().WithMany().HasForeignKey(x => x.RunId);
        var history = model.Entity<DeveloperEventRow>();
        history.HasKey(x => new { x.RunId, x.Sequence });
        history.Property(x => x.TargetId).HasMaxLength(80);
        history.Property(x => x.Kind).HasMaxLength(32);
        history.HasOne<AiRunRow>().WithMany().HasForeignKey(x => x.RunId);
        model.Entity<KnowledgeRow>().Property(x => x.ReportId).HasMaxLength(64);
        model.Entity<KnowledgeRow>().HasIndex(x => new { x.Tenant, x.Series, x.Version }).IsUnique();
        model.Entity<RegressionRow>().Property(x => x.ReportId).HasMaxLength(64);
        model.Entity<RegressionRow>().HasIndex(x => new { x.Tenant, x.ReportId });
        model.Entity<SummaryScheduleRow>().HasKey(x => new { x.Tenant, x.Owner, x.Weekly });
        model.Entity<SummaryScheduleRow>().Property(x => x.Revision).IsConcurrencyToken();
        model.Entity<SummaryRow>().HasIndex(x => new { x.Tenant, x.Owner, x.Weekly, x.ScheduledDate }).IsUnique();
        model.Entity<ExportRow>().HasIndex(x => x.Expires);
    }
}
