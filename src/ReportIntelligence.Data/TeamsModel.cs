using Microsoft.EntityFrameworkCore;

namespace ReportIntelligence.Data;

public sealed partial class WorkspaceDb
{
    internal DbSet<TeamsConnection> TeamsConnections => Set<TeamsConnection>();
    internal DbSet<TeamsConversation> TeamsConversations => Set<TeamsConversation>();
    internal DbSet<TeamsMessage> TeamsMessages => Set<TeamsMessage>();
    internal DbSet<TeamsMessageVersion> TeamsMessageVersions => Set<TeamsMessageVersion>();
    internal DbSet<TeamsMessageAttachment> TeamsMessageAttachments => Set<TeamsMessageAttachment>();
    public DbSet<ConversationResourceGrant> ConversationResourceGrants => Set<ConversationResourceGrant>();
    internal DbSet<TeamsCheckpoint> SynchronizationCheckpoints => Set<TeamsCheckpoint>();
    internal DbSet<TeamsSyncRun> SynchronizationRuns => Set<TeamsSyncRun>();
    internal DbSet<TeamsRequestMetadata> TeamsRequestDetails => Set<TeamsRequestMetadata>();
    internal DbSet<ChangeRequestMessage> ChangeRequestMessages => Set<ChangeRequestMessage>();
    internal DbSet<RequestClarification> RequestClarifications => Set<RequestClarification>();
    internal DbSet<RequestClassificationResult> RequestClassificationResults => Set<RequestClassificationResult>();

    private static void ConfigureTeams(ModelBuilder model)
    {
        const string ordinal = "Latin1_General_100_BIN2";
        var connection = model.Entity<TeamsConnection>();
        connection.HasIndex(x => new { x.TenantId, x.OwnerId, x.Kind }).IsUnique();
        connection.Property(x => x.Revision).IsConcurrencyToken();
        connection.Property(x => x.Name).HasMaxLength(170);

        var conversation = model.Entity<TeamsConversation>();
        conversation.Property(x => x.SourceKey).HasMaxLength(500).UseCollation(ordinal);
        conversation.Property(x => x.Revision).IsConcurrencyToken();
        conversation.Property(x => x.Name).HasMaxLength(170);
        conversation.Property(x => x.ExternalId).HasMaxLength(240);
        conversation.Property(x => x.TeamId).HasMaxLength(240);
        conversation.HasIndex(x => new { x.ConnectionId, x.SourceKey }).IsUnique();
        conversation.HasIndex(x => new { x.Enabled, x.Scheduled, x.NextDue });
        conversation.HasOne<TeamsConnection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.NoAction);

        var message = model.Entity<TeamsMessage>();
        message.Property(x => x.SourceKey).HasMaxLength(481).UseCollation(ordinal);
        message.Property(x => x.ExternalId).HasMaxLength(240);
        message.Property(x => x.ParentId).HasMaxLength(240).UseCollation(ordinal);
        message.Property(x => x.Text).HasMaxLength(1200);
        message.Property(x => x.Author).HasMaxLength(120);
        message.Property(x => x.WebUrl).HasMaxLength(900);
        message.HasIndex(x => new { x.ConversationId, x.SourceKey }).IsUnique();
        message.HasIndex(x => new { x.ConversationId, x.Created });
        message.HasOne<TeamsConversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.NoAction);

        var version = model.Entity<TeamsMessageVersion>();
        version.HasKey(x => new { x.MessageId, x.Version });
        version.Property(x => x.Text).HasMaxLength(1200);
        version.Property(x => x.Author).HasMaxLength(120);
        version.HasOne<TeamsMessage>().WithMany().HasForeignKey(x => x.MessageId);
        var attachment = model.Entity<TeamsMessageAttachment>();
        attachment.HasIndex(x => new { x.MessageId, x.Version });
        attachment.HasOne<TeamsMessageVersion>().WithMany().HasForeignKey(x => new { x.MessageId, x.Version });
        attachment.Property(x => x.Name).HasMaxLength(150);
        attachment.Property(x => x.ExternalId).HasMaxLength(240);
        attachment.Property(x => x.ContentType).HasMaxLength(100);

        var grant = model.Entity<ConversationResourceGrant>();
        grant.HasKey(x => new { x.ConversationId, x.TenantId, x.ObjectId });
        grant.HasIndex(x => new { x.TenantId, x.ObjectId, x.ConversationId });
        grant.HasOne<TeamsConversation>().WithMany().HasForeignKey(x => x.ConversationId);
        var checkpoint = model.Entity<TeamsCheckpoint>();
        checkpoint.HasKey(x => x.ConversationId);
        checkpoint.HasOne<TeamsConversation>().WithOne().HasForeignKey<TeamsCheckpoint>(x => x.ConversationId);
        var run = model.Entity<TeamsSyncRun>();
        run.HasIndex(x => new { x.ConversationId, x.Started });
        run.HasOne<TeamsConversation>().WithMany().HasForeignKey(x => x.ConversationId);
        run.Property(x => x.Error).HasMaxLength(100);
        run.Property(x => x.State).HasMaxLength(25);

        var request = model.Entity<TeamsRequestMetadata>();
        request.HasKey(x => x.InvestigationId);
        request.Property(x => x.Version).IsConcurrencyToken();
        request.HasIndex(x => new { x.ConversationId, x.OriginMessageId }).IsUnique();
        request.HasOne<InvestigationRow>().WithOne().HasForeignKey<TeamsRequestMetadata>(x => x.InvestigationId);
        request.HasOne<TeamsConversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.NoAction);
        request.HasOne<TeamsMessage>().WithMany().HasForeignKey(x => x.OriginMessageId).OnDelete(DeleteBehavior.NoAction);
        request.Property(x => x.MergedInto).HasMaxLength(64);
        request.Property(x => x.ExpectedBehavior).HasMaxLength(1200);
        request.Property(x => x.MissingInformation).HasMaxLength(300);

        var relation = model.Entity<ChangeRequestMessage>();
        relation.HasKey(x => new { x.InvestigationId, x.MessageId });
        relation.HasOne<TeamsRequestMetadata>().WithMany().HasForeignKey(x => x.InvestigationId);
        relation.HasOne<TeamsMessage>().WithMany().HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.NoAction);
        var clarification = model.Entity<RequestClarification>();
        clarification.HasKey(x => new { x.InvestigationId, x.MessageId, x.MessageVersion });
        clarification.HasOne<TeamsRequestMetadata>().WithMany().HasForeignKey(x => x.InvestigationId);
        clarification.HasOne<TeamsMessageVersion>().WithMany().HasForeignKey(x => new { x.MessageId, Version = x.MessageVersion }).OnDelete(DeleteBehavior.NoAction);
        clarification.Property(x => x.Text).HasMaxLength(1200);

        var classification = model.Entity<RequestClassificationResult>();
        classification.HasIndex(x => new { x.InvestigationId, x.ClassifiedAt });
        classification.HasOne<TeamsRequestMetadata>().WithMany().HasForeignKey(x => x.InvestigationId);
        classification.HasOne<TeamsMessageVersion>().WithMany().HasForeignKey(x => new { x.MessageId, Version = x.MessageVersion }).OnDelete(DeleteBehavior.NoAction);
        classification.Property(x => x.Confidence).HasPrecision(4, 3);
        classification.Property(x => x.Producer).HasMaxLength(48);
        classification.Property(x => x.Language).HasMaxLength(8);
    }
}