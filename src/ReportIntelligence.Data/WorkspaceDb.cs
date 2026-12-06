using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using ReportIntelligence.Core;

namespace ReportIntelligence.Data;

public sealed partial class WorkspaceDb(DbContextOptions<WorkspaceDb> options) : DbContext(options)
{
    internal DbSet<InvestigationRow> Investigations => Set<InvestigationRow>();
    internal DbSet<ReviewRow> Reviews => Set<ReviewRow>();
    public DbSet<WorkspaceResourceGrant> ResourceGrants => Set<WorkspaceResourceGrant>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var investigation = modelBuilder.Entity<InvestigationRow>();
        investigation.HasKey(x => x.Id);
        investigation.HasIndex(x => new { x.Priority, x.Id });
        investigation.Property(x => x.Id).HasMaxLength(64);
        investigation.Property(x => x.Title).HasMaxLength(160);
        investigation.Property(x => x.ReportId).HasMaxLength(64);
        investigation.Property(x => x.Version).IsConcurrencyToken();
        foreach (var property in new[] { "OriginalMessage", "Finding", "Before", "Proposed", "Validation", "Risk" })
        {
            investigation.Property<string>(property).HasMaxLength(1200);
        }

        var review = modelBuilder.Entity<ReviewRow>();
        review.HasKey(x => new { x.InvestigationId, x.Version });
        review.Property(x => x.InvestigationId).HasMaxLength(64);
        review.Property(x => x.Actor).HasMaxLength(128);
        review.HasOne<InvestigationRow>().WithMany().HasForeignKey(x => x.InvestigationId);

        var grant = modelBuilder.Entity<WorkspaceResourceGrant>();
        grant.HasKey(x => new { x.TenantId, x.ObjectId, x.Kind, x.ResourceId });
        grant.Property(x => x.ResourceId).HasMaxLength(64).UseCollation("Latin1_General_100_BIN2");
        grant.ToTable(table => table.HasCheckConstraint("CK_ResourceGrants_ResourceId",
            "DATALENGTH([ResourceId]) > 0 AND DATALENGTH([ResourceId]) = 2 * LEN([ResourceId]) AND [ResourceId] NOT LIKE N'%[^A-Za-z0-9_-]%'"));
        ConfigureTeams(modelBuilder);
        ConfigureReporting(modelBuilder);
        ConfigureTechnical(modelBuilder);
        ConfigureAi(modelBuilder);
        ConfigureDeveloper(modelBuilder);
    }
}

public sealed partial class WorkspaceDbFactory : IDesignTimeDbContextFactory<WorkspaceDb>
{
    public WorkspaceDb CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("ConnectionStrings__Workspace")
            ?? "Server=localhost;Database=ReportIntelligence;Integrated Security=true;Encrypt=true";
        return new(new DbContextOptionsBuilder<WorkspaceDb>().UseSqlServer(connection).Options);
    }
}

internal sealed class InvestigationRow
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string ReportId { get; set; }
    public int Priority { get; init; }
    public required string OriginalMessage { get; init; }
    public required string Finding { get; init; }
    public string? Before { get; init; }
    public string? Proposed { get; init; }
    public required string Validation { get; init; }
    public required string Risk { get; init; }
    public ReviewStatus Status { get; set; }
    public int Version { get; set; }
    public Guid? SourceSnapshotId { get; set; }
    public bool SourceOutdated { get; set; }
}

internal sealed class ReviewRow
{
    public required string InvestigationId { get; init; }
    public required string Actor { get; init; }
    public int Version { get; init; }
    public ReviewStatus Status { get; init; }
    public DateTimeOffset At { get; init; }
}
