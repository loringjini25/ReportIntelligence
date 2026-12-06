using Microsoft.EntityFrameworkCore;
using ReportIntelligence.Core;

namespace ReportIntelligence.Data;

internal sealed class AiRunRow
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid Tenant { get; init; }
    public Guid Owner { get; init; }
    public required string RequestId { get; init; }
    public required string ReportId { get; init; }
    public int RequestVersion { get; init; }
    public int? TeamsVersion { get; init; }
    public DateOnly? ReportingDate { get; init; }
    public int Version { get; init; }
    public int Revision { get; set; }
    public int Priority { get; init; }
    public int? Slot { get; set; }
    public AiScope Scope { get; init; }
    public required string Selection { get; init; }
    public required string Provider { get; init; }
    public required string Origin { get; init; }
    public required string Category { get; init; }
    public AiStage Stage { get; set; }
    public AiRunState State { get; set; }
    public bool Active { get; set; } = true;
    public Guid? Lease { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? Issue { get; set; }
    public string? Evidence { get; set; }
    public string? Recommendation { get; set; }
    public AiRunInfo Info(bool outdated = false) => new(Id, RequestId, Version, outdated ? AiRunState.Outdated : State,
        Stage, Provider, Scope, Origin, CreatedAt, CompletedAt, outdated || State == AiRunState.Outdated, Issue);
}
internal sealed class AiCheckpointRow
{
    public Guid RunId { get; init; }
    public int Sequence { get; init; }
    public required string Payload { get; init; }
}
internal sealed class AiUsageRow
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid RunId { get; init; }
    public required string Provider { get; init; }
    public required string Model { get; init; }
    public AiStage Stage { get; init; }
    public int Estimate { get; init; }
    public int? Input { get; set; }
    public int? Output { get; set; }
    public decimal Reservation { get; init; }
    public decimal? Cost { get; set; }
    public long Milliseconds { get; set; }
    public string Status { get; set; } = "Reserved";
    public DateTimeOffset At { get; init; }
    public AiUsageInfo Info() => new(Provider, Model, Stage, Input, Output, Estimate, Cost, Reservation, Milliseconds, Status);
}
internal sealed class AiBudgetRow
{
    public Guid Tenant { get; init; }
    public required string Provider { get; init; }
    public DateOnly Day { get; init; }
    public decimal Reserved { get; set; }
    public int Revision { get; set; }
}
internal sealed class AiProviderSwitch
{
    public Guid Tenant { get; init; }
    public required string Provider { get; init; }
    public bool Enabled { get; set; }
    public int Revision { get; set; }
}
internal sealed class AiRuleRow
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid Tenant { get; init; }
    public Guid Series { get; init; }
    public int Version { get; init; }
    public required string ReportId { get; init; }
    public string? ComponentId { get; init; }
    public string? TechnicalObjectId { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public required string Calculation { get; init; }
    public DateOnly? Starts { get; init; }
    public DateOnly? Ends { get; init; }
    public bool Approved { get; init; }
    public required string Owner { get; init; }
    public required string Source { get; init; }
    public DataClassification Classification { get; init; }
    public RuleLifecycle? GovernanceState { get; init; }
    public string? Area { get; init; }
    public string? Category { get; init; }
    public DateTimeOffset? Created { get; init; }
    public BusinessRuleInfo Info() => new(Id, Series, Version, ReportId, ComponentId, TechnicalObjectId, Title, Description,
        Calculation, Starts, Ends, Approved, Owner, Source, Classification)
        { State = GovernanceState ?? (Approved ? RuleLifecycle.Approved : RuleLifecycle.Draft), Area = Area, Category = Category,
            Created = Created, Reviewed = GovernanceState is RuleLifecycle.Approved or RuleLifecycle.Retired or RuleLifecycle.Rejected or
                RuleLifecycle.Superseded ? Created : null };
}

public sealed partial class WorkspaceDb
{
    internal DbSet<AiRunRow> AiRuns => Set<AiRunRow>();
    internal DbSet<AiCheckpointRow> AiCheckpoints => Set<AiCheckpointRow>();
    internal DbSet<AiUsageRow> AiUsage => Set<AiUsageRow>();
    internal DbSet<AiBudgetRow> AiBudgets => Set<AiBudgetRow>();
    internal DbSet<AiProviderSwitch> AiProviderSwitches => Set<AiProviderSwitch>();
    internal DbSet<AiRuleRow> AiRules => Set<AiRuleRow>();
    private static void ConfigureAi(ModelBuilder model)
    {
        var run = model.Entity<AiRunRow>();
        run.Property(x => x.Revision).IsConcurrencyToken();
        run.Property(x => x.RequestId).HasMaxLength(64);
        run.Property(x => x.ReportId).HasMaxLength(64);
        run.HasIndex(x => new { x.Tenant, x.Owner, x.RequestId, x.Version }).IsUnique();
        run.HasIndex(x => new { x.Tenant, x.RequestId, x.Active }).IsUnique().HasFilter("[Active] = 1");
        run.HasIndex(x => new { x.State, x.CreatedAt });
        run.HasIndex(x => x.Slot).IsUnique().HasFilter("[Slot] IS NOT NULL");
        run.HasOne<InvestigationRow>().WithMany().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Restrict);
        var checkpoint = model.Entity<AiCheckpointRow>();
        checkpoint.HasKey(x => new { x.RunId, x.Sequence });
        checkpoint.HasOne<AiRunRow>().WithMany().HasForeignKey(x => x.RunId);
        model.Entity<AiUsageRow>().Property(x => x.Reservation).HasPrecision(19, 8);
        model.Entity<AiUsageRow>().Property(x => x.Cost).HasPrecision(19, 8);
        model.Entity<AiUsageRow>().HasOne<AiRunRow>().WithMany().HasForeignKey(x => x.RunId);
        var budget = model.Entity<AiBudgetRow>();
        budget.HasKey(x => new { x.Tenant, x.Provider, x.Day });
        budget.Property(x => x.Provider).HasMaxLength(80);
        budget.Property(x => x.Reserved).HasPrecision(19, 8);
        budget.Property(x => x.Revision).IsConcurrencyToken();
        var provider = model.Entity<AiProviderSwitch>();
        provider.HasKey(x => new { x.Tenant, x.Provider });
        provider.Property(x => x.Provider).HasMaxLength(80);
        provider.Property(x => x.Revision).IsConcurrencyToken();
        var rule = model.Entity<AiRuleRow>();
        rule.Property(x => x.ReportId).HasMaxLength(64);
        rule.HasIndex(x => new { x.Tenant, x.ReportId });
        rule.HasIndex(x => new { x.Tenant, x.Series, x.Version }).IsUnique();
    }
}
