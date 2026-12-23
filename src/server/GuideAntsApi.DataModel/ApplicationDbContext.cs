using Microsoft.EntityFrameworkCore;
using GuideAntsApi.DataModel.Database;
using GuideAntsApi.DataModel.Models;

namespace GuideAntsApi.DataModel
{
    public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : DbContext(options)
    {
        public static ApplicationDbContext Factory()
        {
            var builder = new DbContextOptionsBuilder<ApplicationDbContext>();
            var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings:DefaultConnection")
                ?? throw new Exception("Connection string 'ConnectionStrings:DefaultConnection' not found in environment.");
            ApplicationDbContextOptions.Configure(builder, DatabaseProviderSettings.FromEnvironment(), connectionString, new DbProviderTuning(60, false, false));
            return new ApplicationDbContext(builder.Options);
        }

        public DbSet<User> Users { get; set; } = null!;
        public DbSet<UserRole> UserRoles { get; set; } = null!;
        public DbSet<Project> Projects { get; set; } = null!;
        public DbSet<Team> Teams { get; set; } = null!;
        public DbSet<TeamMembership> TeamMemberships { get; set; } = null!;
        public DbSet<ProjectUserRole> ProjectUserRoles { get; set; } = null!;
        public DbSet<ProjectAssistantEnvironment> ProjectAssistantEnvironments { get; set; } = null!;
        public DbSet<TeamAssistantEnvironment> TeamAssistantEnvironments { get; set; } = null!;
        
        public DbSet<NotebookTemplate> NotebookTemplates { get; set; } = null!;
        public DbSet<Notebook> Notebooks { get; set; } = null!;
        public DbSet<ContentFile> ContentFiles { get; set; } = null!;
        public DbSet<ProjectFolder> ProjectFolders { get; set; } = null!;
        public DbSet<Link> Links { get; set; } = null!;
        public DbSet<ProjectExternalAuth> ProjectExternalAuths { get; set; } = null!;
        public DbSet<ExternalOAuthToken> ExternalOAuthTokens { get; set; } = null!;
        public DbSet<OAuthAuthorizationState> OAuthAuthorizationStates { get; set; } = null!;
        public DbSet<CliAuthSession> CliAuthSessions { get; set; } = null!;
        public DbSet<NotebookLink> NotebookLinks { get; set; } = null!;
        public DbSet<SemiStructuredProjectData> SemiStructuredProjectDatas { get; set; } = null!;
        public DbSet<NotebookSemiStructuredData> NotebookSemiStructuredDatas { get; set; } = null!;
        public DbSet<NotebookConversation> NotebookConversations { get; set; } = null!;
        public DbSet<NotebookConversationMessage> NotebookConversationMessages { get; set; } = null!;
        public DbSet<ConversationTurn> ConversationTurns { get; set; } = null!;
        public DbSet<ConversationTurnTrace> ConversationTurnTraces { get; set; } = null!;
        public DbSet<ConversationLock> ConversationLocks { get; set; } = null!;
        public DbSet<AgentInvocation> AgentInvocations { get; set; } = null!;
        public DbSet<AgentInvocationMessage> AgentInvocationMessages { get; set; } = null!;
        public DbSet<MessageEditHistory> MessageEditHistories { get; set; } = null!;
        public DbSet<MessageAttachment> MessageAttachments { get; set; } = null!;
        
        // Keyless entity for conversation current state view
        public DbSet<ConversationCurrentState> ConversationCurrentState { get; set; } = null!;
        public DbSet<ContentFileVersion> ContentFileVersions { get; set; } = null!;
        public DbSet<ContentFileMarkdownShadow> ContentFileMarkdownShadows { get; set; } = null!;
        public DbSet<NotebookFile> NotebookFiles { get; set; } = null!;
        public DbSet<NotebookFileMarkdownShadow> NotebookFileMarkdownShadows { get; set; } = null!;
        public DbSet<DocumentChunk> DocumentChunks { get; set; } = null!;
        public DbSet<FileLineageEvent> FileLineageEvents { get; set; } = null!;
        public DbSet<UsageEvent> UsageEvents { get; set; } = null!;
        public DbSet<UsageReportCategory> UsageReportCategories { get; set; } = null!;
        public DbSet<UsageReportCategoryOperation> UsageReportCategoryOperations { get; set; } = null!;
        public DbSet<JobQueue> JobQueue { get; set; } = null!;
        public DbSet<Notification> Notifications { get; set; } = null!;
        public DbSet<NotificationItem> NotificationItems { get; set; } = null!;
        public DbSet<NotificationUserState> NotificationUserStates { get; set; } = null!;
        public DbSet<NotificationSystemState> NotificationSystemStates { get; set; } = null!;
        public DbSet<UserProjectContextOption> UserProjectContextOptions { get; set; } = null!;
        public DbSet<Model> Models { get; set; } = null!;
        public DbSet<Tool> Tools { get; set; } = null!;
        public DbSet<ExcludedHost> ExcludedHosts { get; set; } = null!;
        public DbSet<Assistant> Assistants { get; set; } = null!;
        public DbSet<GuideMember> GuideMembers { get; set; } = null!;
        public DbSet<AssistantTool> AssistantTools { get; set; } = null!;
        public DbSet<AssistantOpenApiSchema> AssistantOpenApiSchemas { get; set; } = null!;
        public DbSet<AssistantOpenApiOperation> AssistantOpenApiOperations { get; set; } = null!;
        public DbSet<AssistantFile> AssistantFiles { get; set; } = null!;
        public DbSet<AssistantFileMarkdownShadow> AssistantFileMarkdownShadows { get; set; } = null!;
        public DbSet<AssistantSkillMeta> AssistantSkillMetas { get; set; } = null!;
        public DbSet<Skill> Skills { get; set; } = null!;
        public DbSet<SkillVersion> SkillVersions { get; set; } = null!;
        public DbSet<SkillFile> SkillFiles { get; set; } = null!;
        public DbSet<AssistantContextOption> AssistantContextOptions { get; set; } = null!;
        public DbSet<AssistantAuthProvider> AssistantAuthProviders { get; set; } = null!;
        public DbSet<AssistantAuthScope> AssistantAuthScopes { get; set; } = null!;
        public DbSet<AssistantConversationStarter> AssistantConversationStarters { get; set; } = null!;
        public DbSet<PublishedGuide> PublishedGuides { get; set; } = null!;
        public DbSet<ProjectPublishedApi> ProjectPublishedApis { get; set; } = null!;
        public DbSet<ProjectPublishedApiModel> ProjectPublishedApiModels { get; set; } = null!;
        public DbSet<ApplicationSetting> ApplicationSettings { get; set; } = null!;
        public DbSet<LocalModelInstallation> LocalModelInstallations { get; set; } = null!;
        public DbSet<LocalModelOperation> LocalModelOperations { get; set; } = null!;
        public DbSet<ServiceLocalModelInstallation> ServiceLocalModelInstallations { get; set; } = null!;
        public DbSet<HostFolderMount> HostFolderMounts { get; set; } = null!;
        public DbSet<HostFolderMountLink> HostFolderMountLinks { get; set; } = null!;
        public DbSet<SharedWorkingFolder> SharedWorkingFolders { get; set; } = null!;
        public DbSet<SharedWorkingFolderLink> SharedWorkingFolderLinks { get; set; } = null!;
        public DbSet<ProjectScheduledJob> ProjectScheduledJobs { get; set; } = null!;
        public DbSet<ProjectScheduledJobRun> ProjectScheduledJobRuns { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // ------------------------------------------------------------
            // Configure Created column for all entities
            // ------------------------------------------------------------
            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                if (entityType.FindProperty("Created") != null)
                {
                    modelBuilder.Entity(entityType.Name)
                        .Property("Created")
                        .HasDefaultValueSql("GETUTCDATE()");
                }
            }


            // ------------------------------------------------------------
            // Configure unique indexes
            // ------------------------------------------------------------
            // User email uniqueness (case-insensitive)
            modelBuilder.Entity<User>()
                .HasIndex(u => u.Email)
                .IsUnique()
                .HasDatabaseName("IX_Users_Email_Unique");

            // User identity provider uniqueness when both issuer and subject are provided
            modelBuilder.Entity<User>()
                .HasIndex(u => new { u.IdentityIssuer, u.IdentitySubject })
                .IsUnique()
                .HasFilter("[IdentityIssuer] IS NOT NULL AND [IdentitySubject] IS NOT NULL")
                .HasDatabaseName("IX_Users_Identity_Unique");

            modelBuilder.Entity<UserRole>()
                .HasIndex(ur => ur.UserId)
                .IsUnique()
                .HasDatabaseName("IX_UserRoles_UserId_Unique");

            modelBuilder.Entity<User>()
                .Property(u => u.SecurityStamp)
                .HasDefaultValueSql("NEWID()");

            modelBuilder.Entity<User>()
                .Property(u => u.MustChangePassword)
                .HasDefaultValue(false);

            modelBuilder.Entity<ProjectFolder>()
                .HasIndex(pf => new { pf.RelativePath, pf.ProjectId })
                .IsUnique();

            modelBuilder.Entity<Project>()
                .HasIndex(p => p.Slug)
                .IsUnique()
                .HasDatabaseName("IX_Projects_Slug_Unique");

            modelBuilder.Entity<Project>()
                .Property(p => p.IsSystemProject)
                .HasDefaultValue(false);

            modelBuilder.Entity<Notebook>()
                .HasIndex(n => new { n.ProjectId, n.Slug })
                .IsUnique()
                .HasDatabaseName("IX_Notebooks_ProjectId_Slug_Unique");


            // ------------------------------------------------------------
            // Notification history
            // ------------------------------------------------------------
            modelBuilder.Entity<Notification>(b =>
            {
                b.HasKey(x => x.Id);
                b.Property(x => x.Category).HasConversion<byte>();
                b.Property(x => x.Audience).HasConversion<byte>();
                b.Property(x => x.WorkKind).HasConversion<byte>();
                b.HasIndex(x => new { x.Audience, x.LastActivityUtc });
                b.HasIndex(x => new { x.RecipientUserId, x.LastActivityUtc });
                b.HasIndex(x => new { x.GroupKey, x.LastActivityUtc });
            });

            modelBuilder.Entity<NotificationItem>(b =>
            {
                b.HasKey(x => x.Id);
                b.HasOne(x => x.Notification).WithMany(x => x.Items)
                    .HasForeignKey(x => x.NotificationId).OnDelete(DeleteBehavior.Cascade);
                b.HasIndex(x => new { x.NotificationId, x.SubjectKey }).IsUnique();
                b.HasIndex(x => new { x.SubjectKey, x.FixedUtc });
            });

            modelBuilder.Entity<NotificationSystemState>(b =>
            {
                b.Property(x => x.Id).ValueGeneratedNever();
            });

            // ------------------------------------------------------------
            // Configure JobQueue entity and indexes
            // ------------------------------------------------------------
            modelBuilder.Entity<JobQueue>(b =>
            {
                b.HasKey(x => x.Id);
                b.Property(x => x.JobType).HasMaxLength(64).IsRequired();
                b.Property(x => x.Status).HasConversion<byte>();
                
                // No explicit timestamp configuration needed - the existing convention-based
                // loop above will automatically configure the "Created" property
                // with GETUTCDATE() since it follows the established naming convention
                
                // Optimized indexes for job claiming performance
                b.HasIndex(x => new { x.Status, x.AvailableAt, x.Priority, x.Created })
                 .HasDatabaseName("IX_JobQueue_Claiming");
                
                b.HasIndex(x => new { x.JobType, x.Status, x.AvailableAt, x.Priority, x.Created })
                 .HasDatabaseName("IX_JobQueue_TypeClaiming");
                 
                // For lease cleanup operations
                b.HasIndex(x => new { x.Status, x.LeaseUntil })
                 .HasDatabaseName("IX_JobQueue_LeaseCleanup");
                 
                // For correlation tracking (filtered for non-null)
                b.HasIndex(x => x.CorrelationId)
                 .HasFilter("[CorrelationId] IS NOT NULL");

                b.HasIndex(x => new { x.CorrelationId, x.JobType, x.Status })
                 .IsUnique()
                 .HasDatabaseName("IX_JobQueue_CorrelationDedup")
                 .HasFilter("[CorrelationId] IS NOT NULL AND [Status] IN (0, 2)");
            });
            
            modelBuilder.Entity<ContentFileVersion>()
                .HasIndex(cfv => new { cfv.ContentFileId, cfv.VersionNumber })
                .IsUnique();

            modelBuilder.Entity<ContentFileMarkdownShadow>()
                .HasIndex(cfs => cfs.OriginalContentFileVersionId)
                .IsUnique();

            modelBuilder.Entity<ContentFileMarkdownShadow>()
                .HasIndex(cfs => cfs.Status);

            modelBuilder.Entity<NotebookFileMarkdownShadow>()
                .HasIndex(nfs => nfs.OriginalNotebookFileId)
                .IsUnique();

            modelBuilder.Entity<NotebookFileMarkdownShadow>()
                .HasIndex(nfs => nfs.Status);

            modelBuilder.Entity<AssistantFileMarkdownShadow>()
                .HasIndex(afs => afs.OriginalAssistantFileId)
                .IsUnique();

            modelBuilder.Entity<AssistantFileMarkdownShadow>()
                .HasIndex(afs => afs.Status);

            modelBuilder.Entity<AssistantSkillMeta>()
                .HasIndex(m => new { m.AssistantId, m.SkillName })
                .IsUnique();

            modelBuilder.Entity<AssistantSkillMeta>()
                .HasOne(m => m.Assistant)
                .WithMany(a => a.SkillMetas)
                .HasForeignKey(m => m.AssistantId)
                .OnDelete(DeleteBehavior.Cascade);

            // ------------------------------------------------------------
            // Skill catalog (skill store): standalone, versioned skill packages
            // ------------------------------------------------------------
            modelBuilder.Entity<Skill>()
                .HasIndex(sk => sk.Name)
                .IsUnique()
                .HasDatabaseName("IX_Skills_Name_Unique");

            modelBuilder.Entity<Skill>()
                .HasMany(sk => sk.Versions)
                .WithOne(v => v.Skill)
                .HasForeignKey(v => v.SkillId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<SkillVersion>()
                .HasIndex(v => new { v.SkillId, v.Version })
                .IsUnique()
                .HasDatabaseName("IX_SkillVersions_SkillId_Version_Unique");

            modelBuilder.Entity<SkillVersion>()
                .HasMany(v => v.Files)
                .WithOne(f => f.SkillVersion)
                .HasForeignKey(f => f.SkillVersionId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<SkillFile>()
                .HasIndex(f => new { f.SkillVersionId, f.RelativePath })
                .IsUnique()
                .HasDatabaseName("IX_SkillFiles_SkillVersionId_RelativePath_Unique");

            // Installs are copies: removing a catalog entry orphans the install, it never
            // deletes the assistant's own skill files.
            modelBuilder.Entity<AssistantSkillMeta>()
                .HasOne(m => m.Skill)
                .WithMany()
                .HasForeignKey(m => m.SkillId)
                .OnDelete(DeleteBehavior.SetNull);

            // ------------------------------------------------------------
            // DocumentChunk configuration
            // ------------------------------------------------------------
            modelBuilder.Entity<DocumentChunk>(b =>
            {
                b.HasKey(c => c.Id);

                // Relationships
                b.HasOne(c => c.ContentFile)
                 .WithMany()
                 .HasForeignKey(c => c.ContentFileId)
                 .OnDelete(DeleteBehavior.Cascade);

                b.HasOne(c => c.NotebookFile)
                 .WithMany()
                 .HasForeignKey(c => c.NotebookFileId)
                 .OnDelete(DeleteBehavior.Cascade);

                // Properties
                b.Property(c => c.IndexName)
                 .IsRequired()
                 .HasMaxLength(255);

                b.Property(c => c.Embedding)
                 .HasColumnType("vector(1536)");

                b.Property(c => c.Content).IsRequired();

                // Indexes
                b.HasIndex(c => c.IndexName);
                b.HasIndex(c => c.ProjectId);
                b.HasIndex(c => new { c.ProjectId, c.NotebookId });

                b.HasIndex(c => new { c.ContentFileId, c.ChunkIndex })
                 .IsUnique()
                 .HasFilter("[ContentFileId] IS NOT NULL");

                b.HasIndex(c => new { c.NotebookFileId, c.ChunkIndex })
                 .IsUnique()
                 .HasFilter("[NotebookFileId] IS NOT NULL");
            });

            modelBuilder.Entity<NotebookFile>()
                .HasIndex(nf => new { nf.RelativePath, nf.NotebookId })
                .IsUnique();

            modelBuilder.Entity<NotebookFile>()
                .HasIndex(nf => nf.DocumentId)
                .IsUnique();

            // Map Project → HomePageContentFile (optional FK)
            modelBuilder.Entity<Project>()
                .HasOne(p => p.HomePageContentFile)
                .WithMany()
                .HasForeignKey(p => p.HomePageContentFileId)
                .OnDelete(DeleteBehavior.SetNull);

            // ConversationTurn unique index on (ConversationId, TurnIndex)
            modelBuilder.Entity<ConversationTurn>()
                .HasIndex(t => new { t.NotebookConversationId, t.TurnIndex })
                .IsUnique();

            // NotebookConversationMessage indexes for turn-based queries
            modelBuilder.Entity<NotebookConversationMessage>()
                .HasIndex(m => new { m.NotebookConversationId, m.TurnIndex, m.MessageSequence });

            // File-backed attachment uniqueness. Path-only attachments have a
            // nullable NotebookFileId and are deduplicated by the persistence
            // service on their normalized path.
            modelBuilder.Entity<MessageAttachment>()
                .HasIndex(ma => new { ma.MessageId, ma.NotebookFileId })
                .IsUnique()
                .HasFilter("[NotebookFileId] IS NOT NULL");

            modelBuilder.Entity<MessageAttachment>()
                .HasIndex(ma => new { ma.MessageId, ma.OrderIndex })
                .IsUnique();

            // Additional indexes for performance optimization
            modelBuilder.Entity<NotebookConversationMessage>()
                .HasIndex(m => new { m.NotebookConversationId, m.Created });

            modelBuilder.Entity<NotebookConversationMessage>()
                .HasIndex(m => new { m.NotebookConversationId, m.Role, m.Created });

            modelBuilder.Entity<ConversationTurn>()
                .HasIndex(t => new { t.NotebookConversationId, t.TurnIndex })
                .SqlServerIncludeProperties(t => t.AssistantName);

            // Configure default values for ConversationTurn columns
            modelBuilder.Entity<ConversationTurn>()
                .Property(t => t.Status)
                .HasDefaultValue("completed");

            // Fenced stream writes use EF's implicit SaveChanges transaction. Treat the
            // lifecycle fields as optimistic concurrency predicates so a worker cannot pass
            // the active-turn read and then write after Stop or recovery changes the fence.
            modelBuilder.Entity<ConversationTurn>()
                .Property(t => t.Status)
                .IsConcurrencyToken();

            modelBuilder.Entity<ConversationTurn>()
                .Property(t => t.ExecutionId)
                .IsConcurrencyToken();

            modelBuilder.Entity<ConversationTurn>()
                .Property(t => t.LastUpdated)
                .HasDefaultValueSql("GETUTCDATE()");

            // Index for efficient polling by observers
            modelBuilder.Entity<ConversationTurn>()
                .HasIndex(t => new { t.NotebookConversationId, t.LastUpdated })
                .SqlServerIncludeProperties(t => new { t.Status, t.TurnIndex });

            // Check constraint for valid status values
            modelBuilder.Entity<ConversationTurn>()
                .ToTable(t => t.HasCheckConstraint(
                    "CK_Turn_Status",
                    "[Status] IN ('streaming', 'completed', 'cancelled', 'timed_out', 'failed', 'interrupted', 'pending_client_tool')"));

            modelBuilder.Entity<ConversationTurnTrace>()
                .Property(t => t.Updated)
                .HasDefaultValueSql("GETUTCDATE()");

            modelBuilder.Entity<ConversationTurnTrace>()
                .ToTable(t => t.HasCheckConstraint(
                    "CK_ConversationTurnTrace_State",
                    "[CaptureState] IN ('partial', 'completed', 'cancelled', 'failed')"));

            modelBuilder.Entity<MessageEditHistory>()
                .HasIndex(h => h.MessageId);

            // ------------------------------------------------------------
            // Configure FileLineageEvent indexes & constraints
            // ------------------------------------------------------------
            modelBuilder.Entity<FileLineageEvent>()
                .HasIndex(fle => new { fle.FileId, fle.VersionNumber });

            modelBuilder.Entity<FileLineageEvent>()
                .HasIndex(fle => new { fle.ProjectId, fle.Timestamp });

            // Ensure NotebookId presence aligns with FileKind
            // Notebook = 1, Project = 0 per enum
            // Notebook events must carry NotebookId; Project events may carry it
            // optionally (e.g. PublishedToProject / CopiedToNotebook track the source
            // or destination notebook).
            modelBuilder.Entity<FileLineageEvent>()
                .ToTable(t => t.HasCheckConstraint("CK_FileLineageEvent_NotebookId",
                    "FileKind = 0 OR (FileKind = 1 AND NotebookId IS NOT NULL)"));

            // ------------------------------------------------------------
            // Configure relationships with restricted delete behavior
            // ------------------------------------------------------------

            modelBuilder.Entity<User>()
                .HasOne(u => u.ApprovedByUser)
                .WithMany()
                .HasForeignKey(u => u.ApprovedByUserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<UserRole>()
                .HasOne(ur => ur.User)
                .WithMany(u => u.UserRoles)
                .HasForeignKey(ur => ur.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<UserRole>()
                .HasOne(ur => ur.AssignedByUser)
                .WithMany()
                .HasForeignKey(ur => ur.AssignedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
            
            // ------------------------------------------------------------
            // UsageEvents - covering indexes for guide usage queries
            // ------------------------------------------------------------
            modelBuilder.Entity<UsageEvent>(b =>
            {
                // Covering index recommended by Azure for queries filtering by Created and selecting ProjectId and cost/charge columns
                b.HasIndex(x => x.Created)
                    .SqlServerIncludeProperties(x => new { x.ProjectId, x.CostUsd, x.MarkupPercent, x.ChargeUsd });

                // For published guide cost limit checks: filter by NotebookId + Created range and sum ChargeUsd.
                // UsageEvent.NotebookId is nullable, but limit checks use NotebookId != null.
                b.HasIndex(x => new { x.NotebookId, x.Created })
                    .SqlServerIncludeProperties(x => new { x.ChargeUsd })
                    .HasDatabaseName("IX_UsageEvents_NotebookId_Created_ForCostLimits");

                // Covering index for guide usage report consolidated query:
                // Filters: AssistantId, ProjectId, AgentInvocationId, Created
                // Selects: Category, Operation, ConversationId, ValueInput, ValueCachedInput, ValueReasoning, ValueOutput, ChargeUsd
                b.HasIndex(x => new { x.AssistantId, x.ProjectId, x.AgentInvocationId, x.Created })
                    .SqlServerIncludeProperties(x => new { 
                        x.Category, x.Operation, x.ConversationId, 
                        x.ValueInput, x.ValueCachedInput, x.ValueReasoning, x.ValueOutput, x.ChargeUsd 
                    })
                    .HasDatabaseName("IX_UsageEvents_GuideUsageReport");

                // Covering index for crew totals by invoking guide (no joins)
                b.HasIndex(x => new { x.InvokingAssistantId, x.ProjectId, x.Created })
                    .SqlServerIncludeProperties(x => new {
                        x.Category, x.Operation, x.ConversationId,
                        x.ValueInput, x.ValueCachedInput, x.ValueReasoning, x.ValueOutput, x.ChargeUsd
                    })
                    .HasDatabaseName("IX_UsageEvents_GuideInvocationUsage");

                // Covering index for crew usage queries (by AgentInvocationId)
                b.HasIndex(x => x.AgentInvocationId)
                    .SqlServerIncludeProperties(x => new {
                        x.Created, x.Category, x.ConversationId,
                        x.ValueInput, x.ValueCachedInput, x.ValueReasoning, x.ValueOutput, x.ChargeUsd
                    })
                    .HasDatabaseName("IX_UsageEvents_CrewUsage");

                // Covering index for project details "last activity per notebook" aggregation:
                // WHERE ProjectId = X AND NotebookId IS NOT NULL GROUP BY NotebookId SELECT MAX(Created)
                b.HasIndex(x => new { x.ProjectId, x.NotebookId })
                    .SqlServerIncludeProperties(x => new { x.Created })
                    .HasDatabaseName("IX_UsageEvents_ProjectId_NotebookId_ForLastActivity");

                // NotebookConversationMessageId is intentionally NOT a FK constraint.
                // Usage events are immutable historical records that must never be modified
                // or blocked by conversation/message deletion (e.g., retention cleanup).
                // The column is a plain nullable Guid — matching ConversationId and AgentInvocationId.
            });

            // ------------------------------------------------------------
            // Model and Tool catalogs
            // ------------------------------------------------------------
            modelBuilder.Entity<ApplicationSetting>(b =>
            {
                b.HasKey(x => x.SectionName);
                b.Property(x => x.SectionName).HasMaxLength(128).IsRequired();
                b.Property(x => x.JsonValue).HasColumnType("nvarchar(max)").IsRequired();
                b.Property(x => x.SchemaVersion).HasDefaultValue(1);
                b.Property(x => x.CreatedUtc).HasDefaultValueSql("GETUTCDATE()");
                b.Property(x => x.UpdatedUtc).HasDefaultValueSql("GETUTCDATE()");
                b.Property(x => x.RowVersion).IsRowVersion();
            });

            modelBuilder.Entity<LocalModelInstallation>(b =>
            {
                b.Property(x => x.ModelArtifactsJson).HasColumnType("nvarchar(max)").IsRequired();
                b.Property(x => x.ProjectorArtifactsJson).HasColumnType("nvarchar(max)").IsRequired();
                b.Property(x => x.CompanionArtifactsJson).HasColumnType("nvarchar(max)").IsRequired();
                b.Property(x => x.RouterPresetSnapshotJson).HasColumnType("nvarchar(max)").IsRequired();
                b.Property(x => x.CreatedUtc).HasDefaultValueSql("GETUTCDATE()");
                b.Property(x => x.UpdatedUtc).HasDefaultValueSql("GETUTCDATE()");
                b.Property(x => x.RowVersion).IsRowVersion();

                b.HasOne(x => x.Model)
                    .WithOne(m => m.Installation)
                    .HasForeignKey<LocalModelInstallation>(x => x.ModelId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            // Plane B — API-owned install memory for aux local models/bundles.
            // Composite key (ServiceId, ModelRef): one row per installed artifact per service.
            modelBuilder.Entity<ServiceLocalModelInstallation>(b =>
            {
                b.HasKey(x => new { x.ServiceId, x.ModelRef });
                b.Property(x => x.ModelRef).HasMaxLength(512);
                b.Property(x => x.ArtifactsJson).HasColumnType("nvarchar(max)").IsRequired();
                b.Property(x => x.CreatedUtc).HasDefaultValueSql("GETUTCDATE()");
                b.Property(x => x.UpdatedUtc).HasDefaultValueSql("GETUTCDATE()");
                b.Property(x => x.RowVersion).IsRowVersion();
                b.HasIndex(x => x.ServiceId);
            });

            modelBuilder.Entity<LocalModelOperation>(b =>
            {
                b.Property(x => x.ImmutableInputJson).HasColumnType("nvarchar(max)").IsRequired();
                b.Property(x => x.CompletedSideEffectsJson).HasColumnType("nvarchar(max)").IsRequired();
                b.Property(x => x.CreatedUtc).HasDefaultValueSql("GETUTCDATE()");
                b.Property(x => x.UpdatedUtc).HasDefaultValueSql("GETUTCDATE()");
                b.Property(x => x.RowVersion).IsRowVersion();

                b.HasIndex(x => x.ModelId)
                    .HasDatabaseName("IX_LocalModelOperations_ModelId");

                b.HasIndex(x => new { x.Status, x.UpdatedUtc })
                    .HasDatabaseName("IX_LocalModelOperations_Status_UpdatedUtc");

                b.HasIndex(x => x.RouterModelId)
                    .HasFilter("[RouterModelId] IS NOT NULL")
                    .HasDatabaseName("IX_LocalModelOperations_RouterModelId");
            });

            modelBuilder.Entity<Model>(b =>
            {
                // Note: ModelId is already the primary key, no separate unique index needed
                b.HasIndex(x => new { x.IsActive, x.DisplayOrder });
                b.Property(x => x.ReasoningChoicesJson).HasColumnType("nvarchar(max)");
                b.Property(x => x.SamplingParametersJson).HasColumnType("nvarchar(max)").IsRequired();
                b.Property(x => x.ThinkingControlJson).HasColumnType("nvarchar(max)").IsRequired();
                b.Property(x => x.RequestFieldsWhenToolsPresentJson).HasColumnType("nvarchar(max)").IsRequired().HasDefaultValue("{}");
            });

            modelBuilder.Entity<Tool>(b =>
            {
                b.HasIndex(x => x.ToolType).IsUnique();
                b.HasIndex(x => new { x.Category, x.IsActive, x.DisplayOrder });
            });

            modelBuilder.Entity<ExcludedHost>(b =>
            {
                b.HasIndex(x => x.Host).IsUnique();
                b.HasIndex(x => x.Created);
                b.Property(x => x.Host).HasMaxLength(255).IsRequired();
                b.Property(x => x.Reason).HasMaxLength(1024);
            });

            // Seed tools
            modelBuilder.Entity<Tool>().HasData(
                new
                {
                    Id = new Guid("b0000000-0000-0000-0000-00000000000d"),
                    ToolType = "WebSearch",
                    DisplayName = "Web Search",
                    Description = "Search the web using searXNG.",
                    Category = "Search",
                    IsActive = true,
                    DisplayOrder = 0,
                    Created = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                },
                new
                {
                    Id = new Guid("b0000000-0000-0000-0000-000000000001"),
                    ToolType = "ReadWeb",
                    DisplayName = "Read Web",
                    Description = "Reads a web page URL and extracts requested content from it.",
                    Category = "Search",
                    IsActive = true,
                    DisplayOrder = 1,
                    Created = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                },
                new
                {
                    Id = new Guid("b0000000-0000-0000-0000-00000000000e"),
                    ToolType = "GetContentFromUrl",
                    DisplayName = "Get Content From URL",
                    Description = "Fetch a web page and convert it to markdown.",
                    Category = "Search",
                    IsActive = true,
                    DisplayOrder = 4,
                    Created = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                },
                new
                {
                    Id = new Guid("b0000000-0000-0000-0000-000000000002"),
                    ToolType = "generate_image",
                    DisplayName = "Generate Image",
                    Description = "Generate an image using AI.",
                    Category = "Media",
                    IsActive = true,
                    DisplayOrder = 1,
                    Created = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                },
                new
                {
                    Id = new Guid("b0000000-0000-0000-0000-000000000003"),
                    ToolType = "generate_podcast",
                    DisplayName = "Generate Podcast",
                    Description = "Generate a WAV podcast from SSML.",
                    Category = "Media",
                    IsActive = true,
                    DisplayOrder = 2,
                    Created = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                },
                new
                {
                    Id = new Guid("b0000000-0000-0000-0000-000000000005"),
                    ToolType = "MakeImageFromImage",
                    DisplayName = "Edit Image",
                    Description = "Edit or modify an existing notebook image using AI.",
                    Category = "Media",
                    IsActive = true,
                    DisplayOrder = 3,
                    Created = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                },
                new
                {
                    Id = new Guid("b0000000-0000-0000-0000-000000000007"),
                    ToolType = "make_diagram",
                    DisplayName = "Make Diagram",
                    Description = "Execute PlantUML to generate diagrams.",
                    Category = "Code",
                    IsActive = true,
                    DisplayOrder = 1,
                    Created = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                },
                new
                {
                    Id = new Guid("b0000000-0000-0000-0000-000000000008"),
                    ToolType = "run_bash",
                    DisplayName = "Run Bash",
                    Description = "Execute bash in a container.",
                    Category = "Code",
                    IsActive = true,
                    DisplayOrder = 2,
                    Created = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                },
                new
                {
                    Id = new Guid("b0000000-0000-0000-0000-000000000009"),
                    ToolType = "run_python",
                    DisplayName = "Run Python",
                    Description = "Execute Python in a container.",
                    Category = "Code",
                    IsActive = true,
                    DisplayOrder = 3,
                    Created = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                },
                new
                {
                    Id = new Guid("b0000000-0000-0000-0000-00000000000a"),
                    ToolType = "search_notebook",
                    DisplayName = "Search Notebook",
                    Description = "Search inside the current notebook.",
                    Category = "Search",
                    IsActive = true,
                    DisplayOrder = 2,
                    Created = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                },
                new
                {
                    Id = new Guid("b0000000-0000-0000-0000-00000000000b"),
                    ToolType = "search_project",
                    DisplayName = "Search Project",
                    Description = "Search inside the whole project.",
                    Category = "Search",
                    IsActive = true,
                    DisplayOrder = 3,
                    Created = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                },
                new
                {
                    Id = new Guid("b0000000-0000-0000-0000-00000000000c"),
                    ToolType = "set_user_context_options",
                    DisplayName = "Set Context Options",
                    Description = "Set user context options.",
                    Category = "Integration",
                    IsActive = true,
                    DisplayOrder = 1,
                    Created = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                },
                new
                {
                    Id = new Guid("b0000000-0000-0000-0000-000000000010"),
                    ToolType = "InvokeSubAgent",
                    DisplayName = "Invoke Subagent",
                    Description = "Spawns a one-level subagent of this guide. The subagent runs with this guide's definition and tools (except the subagent tool itself) and returns its last message.",
                    Category = "Agents",
                    IsActive = true,
                    DisplayOrder = 0,
                    Created = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                }
            );
            
            // ------------------------------------------------------------
            // Assistant/Guide entities
            // ------------------------------------------------------------
            modelBuilder.Entity<Assistant>(b =>
            {
                b.HasIndex(x => new { x.OwnerTeamId, x.Name })
                 .IsUnique()
                 .HasFilter("[OwnerTeamId] IS NOT NULL")
                 .HasDatabaseName("IX_Assistants_OwnerTeamId_Name_Unique");

                b.HasIndex(x => new { x.OwnerTeamId, x.Kind })
                 .HasDatabaseName("IX_Assistants_OwnerTeamId_Kind");
                 
                b.Property(x => x.ReasoningEffort).HasMaxLength(64).HasComment("Model-specific reasoning effort value.");
                b.Property(x => x.ToolResourcesJson).HasColumnType("nvarchar(max)");
                b.Property(x => x.MetadataJson).HasColumnType("nvarchar(max)");
                b.Property(x => x.Kind).HasConversion<byte>().HasComment("AssistantKind discriminator");
                b.Property(x => x.DefaultEnvironmentConfigJson).HasColumnType("nvarchar(max)");
                b.Property(x => x.AvatarImageBytes).HasColumnType("varbinary(max)");
                b.Property(x => x.HomePageMarkdown).HasColumnType("nvarchar(max)");
                

                b.HasOne(x => x.Model)
                 .WithMany(m => m.Assistants)
                 .HasForeignKey(x => x.ModelId)
                 .OnDelete(DeleteBehavior.SetNull);

                b.HasOne(x => x.OwnerTeam)
                 .WithMany()
                 .HasForeignKey(x => x.OwnerTeamId)
                 .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<AssistantTool>(b =>
            {
                b.HasKey(x => new { x.AssistantId, x.ToolId });

                b.HasOne(x => x.Assistant)
                 .WithMany(a => a.Tools)
                 .HasForeignKey(x => x.AssistantId)
                 .OnDelete(DeleteBehavior.Cascade);

                b.HasOne(x => x.Tool)
                 .WithMany(t => t.AssistantTools)
                 .HasForeignKey(x => x.ToolId)
                 .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<AssistantOpenApiSchema>(b =>
            {
                b.HasIndex(x => new { x.AssistantId, x.Name }).IsUnique();
                b.HasIndex(x => x.ApiHost);
                b.Property(x => x.SpecificationJson).HasColumnType("nvarchar(max)");

                b.HasOne(x => x.Assistant)
                 .WithMany(a => a.OpenApiSchemas)
                 .HasForeignKey(x => x.AssistantId)
                 .OnDelete(DeleteBehavior.Cascade);

                b.HasOne(x => x.AuthProvider)
                 .WithMany()
                 .HasForeignKey(x => x.AuthProviderId)
                 .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<AssistantOpenApiOperation>(b =>
            {
                b.HasIndex(x => new { x.SchemaId, x.OperationId }).IsUnique();
                b.Property(x => x.ToolDefinitionJson).HasColumnType("nvarchar(max)");
                b.Property(x => x.SchemaFragmentJson).HasColumnType("nvarchar(max)");

                b.HasOne(x => x.Schema)
                 .WithMany(s => s.Operations)
                 .HasForeignKey(x => x.SchemaId)
                 .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<AssistantFile>(b =>
            {
                b.HasIndex(x => new { x.AssistantId, x.RelativePath }).IsUnique();
                b.Property(x => x.ContentBytes).HasColumnType("varbinary(max)");

                b.HasOne(x => x.Assistant)
                 .WithMany(a => a.Files)
                 .HasForeignKey(x => x.AssistantId)
                 .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<AssistantContextOption>(b =>
            {
                b.HasKey(x => new { x.AssistantId, x.Key });
                b.Property(x => x.Key).IsRequired().HasMaxLength(128);
                b.Property(x => x.Value).HasMaxLength(1024);

                b.HasOne(x => x.Assistant)
                 .WithMany(a => a.ContextOptions)
                 .HasForeignKey(x => x.AssistantId)
                 .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<AssistantAuthProvider>(b =>
            {
                b.HasIndex(x => x.ProviderId);
                b.Property(x => x.AuthType).HasMaxLength(32);
                b.Property(x => x.ValueTemplate).HasMaxLength(512);
                b.Property(x => x.HeaderName).HasMaxLength(100);
                b.Property(x => x.ClientId).HasMaxLength(200);
                b.Property(x => x.Tenant).HasMaxLength(100);
                b.Property(x => x.UserConfigPolicy).HasMaxLength(50);
            });

            modelBuilder.Entity<AssistantAuthScope>(b =>
            {
                b.HasKey(x => new { x.AssistantAuthProviderId, x.Scope });

                b.HasOne(x => x.AssistantAuthProvider)
                 .WithMany(p => p.Scopes)
                 .HasForeignKey(x => x.AssistantAuthProviderId)
                 .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<ProjectAssistantEnvironment>(b =>
            {
                b.HasKey(x => new { x.ProjectId, x.AssistantId });
                b.HasIndex(x => x.AssistantId);
                b.Property(x => x.EnvironmentConfigJson).HasColumnType("nvarchar(max)");

                b.HasOne(x => x.Project)
                 .WithMany(p => p.AssistantEnvironments)
                 .HasForeignKey(x => x.ProjectId)
                 .OnDelete(DeleteBehavior.Cascade);

                b.HasOne(x => x.Assistant)
                 .WithMany()
                 .HasForeignKey(x => x.AssistantId)
                 .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<TeamAssistantEnvironment>(b =>
            {
                b.HasKey(x => x.Id);
                b.HasIndex(x => new { x.TeamId, x.AssistantId })
                 .IsUnique()
                 .HasDatabaseName("IX_TeamAssistantEnvironments_TeamId_AssistantId_Unique");
                b.HasIndex(x => x.AssistantId)
                 .HasDatabaseName("IX_TeamAssistantEnvironments_AssistantId");
                b.Property(x => x.EnvironmentConfigJson).HasColumnType("nvarchar(max)");
                b.Property(x => x.Created).HasDefaultValueSql("GETUTCDATE()");

                b.HasOne(x => x.Team)
                 .WithMany(t => t.AssistantEnvironments)
                 .HasForeignKey(x => x.TeamId)
                 .OnDelete(DeleteBehavior.Cascade);

                b.HasOne(x => x.Assistant)
                 .WithMany()
                 .HasForeignKey(x => x.AssistantId)
                 .OnDelete(DeleteBehavior.Cascade);
            });


            modelBuilder.Entity<AssistantConversationStarter>(b =>
            {
                b.HasIndex(x => new { x.AssistantId, x.OrderIndex }).IsUnique();

                b.HasOne(x => x.Assistant)
                 .WithMany(a => a.ConversationStarters)
                 .HasForeignKey(x => x.AssistantId)
                 .OnDelete(DeleteBehavior.Cascade);
            });

            // ------------------------------------------------------------
            // GuideMember (many-to-many: Guides ↔ Assistants for crew)
            // ------------------------------------------------------------
            modelBuilder.Entity<GuideMember>(b =>
            {
                b.HasKey(x => new { x.GuideId, x.AssistantId });
                
                b.HasIndex(x => x.AssistantId);
                b.HasIndex(x => new { x.GuideId, x.DisplayOrder });

                b.HasOne(x => x.Guide)
                 .WithMany(a => a.CrewMembers)
                 .HasForeignKey(x => x.GuideId)
                 .OnDelete(DeleteBehavior.Cascade);

                b.HasOne(x => x.Assistant)
                 .WithMany(a => a.GuideMemberships)
                 .HasForeignKey(x => x.AssistantId)
                 .OnDelete(DeleteBehavior.Restrict);
            });

            // ------------------------------------------------------------
            // PublishedGuide configuration
            // ------------------------------------------------------------
            modelBuilder.Entity<PublishedGuide>(b =>
            {
                // Explicit auth mode (int column, not null, default Anonymous = 0)
                b.Property(x => x.AuthMode)
                 .HasConversion<int>()
                 .IsRequired()
                 .HasDefaultValue(PublishedGuideAuthMode.Anonymous);

                // Speech-to-text (voice input) is enabled by default for published guides.
                b.Property(x => x.ShowSpeechToText)
                 .IsRequired()
                 .HasDefaultValue(true);

                // Index for looking up all published guides for a specific guide
                b.HasIndex(x => x.GuideId);
                
                // Unique index on NotebookId - each notebook can only be associated with one published guide
                b.HasIndex(x => x.NotebookId).IsUnique();
                
                // Index for filtering active published guides
                b.HasIndex(x => new { x.Active, x.Created });
                
                // Index for querying published guides by guide and active status
                b.HasIndex(x => new { x.GuideId, x.Active });
                
                // Index for filtering published guides by auth requirement (webhook URL presence)
                b.HasIndex(x => x.AuthValidationWebhookUrl)
                 .HasFilter("[AuthValidationWebhookUrl] IS NOT NULL");

                // Unique index on FriendlyName (case-insensitive uniqueness, filtered to exclude NULLs)
                b.HasIndex(x => x.FriendlyName)
                 .IsUnique()
                 .HasFilter("[FriendlyName] IS NOT NULL");

                b.HasOne(x => x.Guide)
                 .WithMany()
                 .HasForeignKey(x => x.GuideId)
                 .OnDelete(DeleteBehavior.Restrict);

                b.HasOne(x => x.Notebook)
                 .WithMany()
                 .HasForeignKey(x => x.NotebookId)
                 .OnDelete(DeleteBehavior.Restrict);
            });

            // ------------------------------------------------------------
            // ProjectPublishedApi configuration (project-level wire API; models are guides)
            // ------------------------------------------------------------
            modelBuilder.Entity<ProjectPublishedApi>(b =>
            {
                // Exactly one published API configuration per project
                b.HasIndex(x => x.ProjectId).IsUnique();

                b.Property(x => x.WireApiConfigJson).HasColumnType("nvarchar(max)");

                b.HasOne(x => x.Project)
                 .WithMany()
                 .HasForeignKey(x => x.ProjectId)
                 .OnDelete(DeleteBehavior.Cascade);

                b.HasMany(x => x.Models)
                 .WithOne(x => x.ProjectPublishedApi)
                 .HasForeignKey(x => x.ProjectPublishedApiId)
                 .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<ProjectPublishedApiModel>(b =>
            {
                b.Property(x => x.ModelName).HasMaxLength(100);

                // One model per name per published API (ModelName null falls back to Guide.Name)
                b.HasIndex(x => new { x.ProjectPublishedApiId, x.ModelName }).IsUnique()
                 .HasFilter("[ModelName] IS NOT NULL");

                // A guide is exposed at most once per published API
                b.HasIndex(x => new { x.ProjectPublishedApiId, x.GuideId }).IsUnique();

                // Lookup by guide (cleanup when a guide is deleted)
                b.HasIndex(x => x.GuideId);

                b.HasOne(x => x.Guide)
                 .WithMany()
                 .HasForeignKey(x => x.GuideId)
                 .OnDelete(DeleteBehavior.Restrict);
            });

            // Project
            modelBuilder.Entity<Notebook>()
                .HasOne(n => n.Project)
                .WithMany(p => p.Notebooks)
                .HasForeignKey(n => n.ProjectId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<ContentFile>()
                .HasOne(cf => cf.Project)
                .WithMany(p => p.ContentFiles)
                .HasForeignKey(cf => cf.ProjectId)
                .OnDelete(DeleteBehavior.Restrict);
            




            // GuideId references Assistants table (guides) - nullable for legacy data
            modelBuilder.Entity<Notebook>()
                .HasOne(n => n.Guide)
                .WithMany()
                .HasForeignKey(n => n.GuideId)
                .OnDelete(DeleteBehavior.Restrict)
                .IsRequired(false);

            modelBuilder.Entity<ProjectFolder>()
                .HasOne(pf => pf.Project)
                .WithMany(p => p.Folders)
                .HasForeignKey(pf => pf.ProjectId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<ProjectFolder>()
                .HasOne(pf => pf.ParentFolder)
                .WithMany(pf => pf.SubFolders)
                .HasForeignKey(pf => pf.ParentFolderId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<ContentFile>()
                .HasOne(cf => cf.Folder)
                .WithMany(pf => pf.ContentFiles)
                .HasForeignKey(cf => cf.FolderId)
                .OnDelete(DeleteBehavior.SetNull);
            
            modelBuilder.Entity<ContentFileVersion>()
                .HasOne(cfv => cfv.OriginVersion)
                .WithMany()
                .HasForeignKey(cfv => cfv.OriginVersionId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Link>()
                .HasOne(l => l.Project)
                .WithMany(p => p.Links)
                .HasForeignKey(l => l.ProjectId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<ProjectExternalAuth>()
                .HasIndex(e => new { e.ProjectId, e.ProviderId })
                .IsUnique();
            modelBuilder.Entity<ProjectExternalAuth>()
                .Property(e => e.AuthType)
                .HasMaxLength(32);

            modelBuilder.Entity<ExternalOAuthToken>()
                .HasIndex(e => new { e.UserId, e.ProviderId })
                .IsUnique()
                .HasDatabaseName("IX_ExternalOAuthTokens_UserId_ProviderId_Unique");

            modelBuilder.Entity<ExternalOAuthToken>()
                .HasIndex(e => e.ExpiresAt);

            modelBuilder.Entity<ExternalOAuthToken>()
                .Property(e => e.Updated)
                .HasDefaultValueSql("GETUTCDATE()");

            modelBuilder.Entity<ExternalOAuthToken>()
                .HasOne(e => e.User)
                .WithMany(u => u.ExternalOAuthTokens)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<ExternalOAuthToken>()
                .HasOne(e => e.Project)
                .WithMany()
                .HasForeignKey(e => e.ProjectId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<OAuthAuthorizationState>()
                .HasIndex(e => new { e.UserId, e.ProviderId })
                .HasDatabaseName("IX_OAuthAuthorizationStates_UserId_ProviderId");

            modelBuilder.Entity<OAuthAuthorizationState>()
                .HasIndex(e => e.ExpiresAt);

            modelBuilder.Entity<OAuthAuthorizationState>()
                .HasOne(e => e.User)
                .WithMany(u => u.OAuthAuthorizationStates)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<CliAuthSession>()
                .HasIndex(e => e.ExpiresAt);

            modelBuilder.Entity<CliAuthSession>()
                .HasOne(e => e.User)
                .WithMany(u => u.CliAuthSessions)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<SemiStructuredProjectData>()
                .HasOne(sd => sd.Project)
                .WithMany(p => p.SemiStructuredDatas)
                .HasForeignKey(sd => sd.ProjectId)
                .OnDelete(DeleteBehavior.Restrict);

            // ------------------------------------------------------------
            // Configure NotebookConversation one-to-many with Notebook
            // ------------------------------------------------------------
            modelBuilder.Entity<Notebook>()
                .HasMany(n => n.Conversations)
                .WithOne(c => c.Notebook)
                .HasForeignKey(c => c.NotebookId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<NotebookConversationMessage>()
                .HasOne(m => m.NotebookConversation)
                .WithMany(c => c.Messages)
                .HasForeignKey(m => m.NotebookConversationId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<NotebookConversationMessage>()
                .HasOne(m => m.User)
                .WithMany()
                .HasForeignKey(m => m.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<NotebookConversationMessage>()
                .HasOne(m => m.LastEditedByUser)
                .WithMany()
                .HasForeignKey(m => m.LastEditedByUserId)
                .OnDelete(DeleteBehavior.Restrict);

            // ------------------------------------------------------------
            // Configure ConversationTurn relationships
            // ------------------------------------------------------------
            modelBuilder.Entity<ConversationTurn>()
                .HasOne(t => t.NotebookConversation)
                .WithMany(c => c.Turns)
                .HasForeignKey(t => t.NotebookConversationId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<NotebookConversationMessage>()
                .HasOne(m => m.ConversationTurn)
                .WithMany(t => t.Messages)
                .HasForeignKey(m => new { m.NotebookConversationId, m.TurnIndex })
                .HasPrincipalKey(t => new { t.NotebookConversationId, t.TurnIndex })
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<ConversationTurnTrace>()
                .HasOne(t => t.ConversationTurn)
                .WithOne()
                .HasForeignKey<ConversationTurnTrace>(t => t.ConversationTurnId)
                .OnDelete(DeleteBehavior.Cascade);

            // ------------------------------------------------------------
            // Configure ConversationLock relationships
            // ------------------------------------------------------------
            modelBuilder.Entity<ConversationLock>()
                .HasOne(l => l.NotebookConversation)
                .WithMany()
                .HasForeignKey(l => l.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);

            // Check constraint for lock expiration
            modelBuilder.Entity<ConversationLock>()
                .ToTable(t => t.HasCheckConstraint("CK_ExpiresInFuture", "[ExpiresAt] > [LockedAt]"));

            // ------------------------------------------------------------
            // Configure MessageAttachment relationships
            // ------------------------------------------------------------
            modelBuilder.Entity<MessageAttachment>()
                .HasOne(ma => ma.Message)
                .WithMany(m => m.Attachments)
                .HasForeignKey(ma => ma.MessageId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<MessageAttachment>()
                .HasOne(ma => ma.NotebookFile)
                .WithMany()
                .HasForeignKey(ma => ma.NotebookFileId)
                .OnDelete(DeleteBehavior.Restrict);

            // ------------------------------------------------------------
            // Configure MessageEditHistory one-to-one and user FKs
            // ------------------------------------------------------------
            modelBuilder.Entity<MessageEditHistory>()
                .HasOne(h => h.Message)
                .WithOne(m => m.EditHistory)
                .HasForeignKey<MessageEditHistory>(h => h.MessageId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<MessageEditHistory>()
                .HasOne(h => h.FirstEditedByUser)
                .WithMany()
                .HasForeignKey(h => h.FirstEditedByUserId)
                .OnDelete(DeleteBehavior.Restrict);

            // Self-reference for source notebook traceability (no cascade delete)
            modelBuilder.Entity<Notebook>()
                .HasOne(n => n.SourceNotebook)
                .WithMany()
                .HasForeignKey(n => n.SourceNotebookId)
                .OnDelete(DeleteBehavior.Restrict);

            // Reference to source conversation message (restrict delete)
            modelBuilder.Entity<Notebook>()
                .HasOne(n => n.SourceConversationMessage)
                .WithMany()
                .HasForeignKey(n => n.SourceConversationMessageId)
                .OnDelete(DeleteBehavior.Restrict);

            // Home page file reference (nullable FK, no special delete behavior needed)
            modelBuilder.Entity<Notebook>()
                .HasOne(n => n.HomePageFile)
                .WithMany()
                .HasForeignKey(n => n.HomePageFileId);

            // Home page conversation reference (nullable FK, no special delete behavior needed)
            modelBuilder.Entity<Notebook>()
                .HasOne(n => n.HomePageConversation)
                .WithMany()
                .HasForeignKey(n => n.HomePageConversationId);

            modelBuilder.Entity<NotebookFile>()
                .HasOne(nf => nf.Notebook)
                .WithMany(n => n.NotebookFiles)
                .HasForeignKey(nf => nf.NotebookId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<ContentFileVersion>()
                .HasOne(cfv => cfv.OriginNotebookFile)
                .WithMany()
                .HasForeignKey(cfv => cfv.OriginNotebookFileId)
                .OnDelete(DeleteBehavior.Restrict);

            // Configure relationship for OriginalFolderId (lineage tracking)
            modelBuilder.Entity<ContentFileVersion>()
                .HasOne(cfv => cfv.OriginalFolder)
                .WithMany()
                .HasForeignKey(cfv => cfv.OriginalFolderId)
                .OnDelete(DeleteBehavior.Restrict);

            // ------------------------------------------------------------
            // Configure UserProjectContextOption
            // ------------------------------------------------------------
            modelBuilder.Entity<UserProjectContextOption>(cfg =>
            {
                cfg.ToTable("UserProjectContextOption");
                cfg.HasKey(x => new { x.UserId, x.ProjectId, x.Key });

                // Lookup optimisation for "all users options in a project"
                cfg.HasIndex(x => new { x.ProjectId, x.Key });

                cfg.HasOne(x => x.User)
                   .WithMany()
                   .HasForeignKey(x => x.UserId)
                   .OnDelete(DeleteBehavior.Cascade);

                cfg.HasOne(x => x.Project)
                   .WithMany()
                   .HasForeignKey(x => x.ProjectId)
                   .OnDelete(DeleteBehavior.Cascade);
            });

            // ------------------------------------------------------------
            // Configure AgentInvocation relationships
            // ------------------------------------------------------------
            modelBuilder.Entity<AgentInvocation>()
                .HasOne(ai => ai.ParentConversation)
                .WithMany()
                .HasForeignKey(ai => ai.ParentConversationId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<AgentInvocation>()
                .HasOne(ai => ai.ParentInvocation)
                .WithMany(ai => ai.ChildInvocations)
                .HasForeignKey(ai => ai.ParentInvocationId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<AgentInvocation>()
                .HasIndex(ai => ai.AssistantId);

            modelBuilder.Entity<AgentInvocation>()
                .HasOne(ai => ai.Assistant)
                .WithMany(a => a.AgentInvocations)
                .HasForeignKey(ai => ai.AssistantId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<AgentInvocationMessage>()
                .HasOne(m => m.AgentInvocation)
                .WithMany(ai => ai.Messages)
                .HasForeignKey(m => m.AgentInvocationId)
                .OnDelete(DeleteBehavior.Cascade);

            // ------------------------------------------------------------
            // Configure ConversationCurrentState view
            // ------------------------------------------------------------
            modelBuilder.Entity<ConversationCurrentState>()
                .ToView("ConversationCurrentState")
                .HasNoKey();

            // ------------------------------------------------------------
            // Host folder mounts (metadata only — never cascade host content)
            // ------------------------------------------------------------
            modelBuilder.Entity<HostFolderMount>(b =>
            {
                b.Property(m => m.SourceSpec).HasColumnType("nvarchar(max)").IsRequired();
                b.Property(m => m.Scope).HasConversion<int>();
                b.Property(m => m.SourceKind).HasConversion<int>();
                b.Property(m => m.Status).HasConversion<int>();
                b.Property(m => m.CreatedUtc).HasDefaultValueSql("GETUTCDATE()");
                b.Property(m => m.UpdatedUtc).HasDefaultValueSql("GETUTCDATE()");

                b.HasOne(m => m.Project)
                    .WithMany()
                    .HasForeignKey(m => m.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);

                b.HasOne(m => m.Notebook)
                    .WithMany()
                    .HasForeignKey(m => m.NotebookId)
                    .OnDelete(DeleteBehavior.Restrict);

                b.HasOne(m => m.CreatedByUser)
                    .WithMany()
                    .HasForeignKey(m => m.CreatedByUserId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<ProjectScheduledJob>(b =>
            {
                b.Property(j => j.JobType).HasConversion<byte>();
                b.Property(j => j.LastRunStatus).HasConversion<byte>();
                b.Property(j => j.Prompt).HasColumnType("nvarchar(max)");
                b.Property(j => j.RowVersion).IsRowVersion();

                b.HasOne(j => j.Project)
                    .WithMany(p => p.ScheduledJobs)
                    .HasForeignKey(j => j.ProjectId)
                    .OnDelete(DeleteBehavior.Restrict);

                b.HasOne(j => j.Notebook)
                    .WithMany()
                    .HasForeignKey(j => j.NotebookId)
                    .OnDelete(DeleteBehavior.Restrict);

                b.HasOne(j => j.ScriptNotebookFile)
                    .WithMany()
                    .HasForeignKey(j => j.ScriptNotebookFileId)
                    .OnDelete(DeleteBehavior.Restrict);

                b.HasOne(j => j.CreatedByUser)
                    .WithMany()
                    .HasForeignKey(j => j.CreatedByUserId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<ProjectScheduledJobRun>(b =>
            {
                b.Property(r => r.TriggeredBy).HasConversion<byte>();
                b.Property(r => r.Status).HasConversion<byte>();
                b.Property(r => r.StandardOutput).HasColumnType("nvarchar(max)");
                b.Property(r => r.StandardError).HasColumnType("nvarchar(max)");

                b.HasOne(r => r.ScheduledJob)
                    .WithMany(j => j.Runs)
                    .HasForeignKey(r => r.ScheduledJobId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<HostFolderMountLink>(b =>
            {
                b.Property(l => l.Status).HasConversion<int>();

                b.HasOne(l => l.HostFolderMount)
                    .WithMany(m => m.Links)
                    .HasForeignKey(l => l.HostFolderMountId)
                    .OnDelete(DeleteBehavior.Cascade);

                b.HasOne(l => l.Notebook)
                    .WithMany()
                    .HasForeignKey(l => l.NotebookId)
                    .OnDelete(DeleteBehavior.Cascade);

                // Plan §9: at most one active mapping per leaf per notebook.
                b.HasIndex(l => new { l.NotebookId, l.LinkRelativePath })
                    .IsUnique()
                    .HasFilter("[Status] IN (0, 1, 2)")
                    .HasDatabaseName("IX_HostFolderMountLinks_NotebookId_LinkRelativePath_ActiveUnique");
            });

            // ------------------------------------------------------------
            // Shared working folders (metadata only — never cascade shared bytes;
            // bytes live under {FileStorage:Path}/projects/shared/{projectId}/{folderKey})
            // ------------------------------------------------------------
            modelBuilder.Entity<SharedWorkingFolder>(b =>
            {
                b.Property(m => m.Status).HasConversion<int>();
                b.Property(m => m.CreatedUtc).HasDefaultValueSql("GETUTCDATE()");
                b.Property(m => m.UpdatedUtc).HasDefaultValueSql("GETUTCDATE()");

                b.HasOne(m => m.Project)
                    .WithMany()
                    .HasForeignKey(m => m.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);

                b.HasOne(m => m.CreatedByUser)
                    .WithMany()
                    .HasForeignKey(m => m.CreatedByUserId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<SharedWorkingFolderLink>(b =>
            {
                b.Property(l => l.Status).HasConversion<int>();

                b.HasOne(l => l.SharedWorkingFolder)
                    .WithMany(m => m.Links)
                    .HasForeignKey(l => l.SharedWorkingFolderId)
                    .OnDelete(DeleteBehavior.Cascade);

                b.HasOne(l => l.Notebook)
                    .WithMany()
                    .HasForeignKey(l => l.NotebookId)
                    .OnDelete(DeleteBehavior.Cascade);

                // At most one active link per leaf per notebook. Raw-integer filter
                // (PendingLink=0, Linked=1) so the Postgres model-guard passes (plan §5/E3).
                b.HasIndex(l => new { l.NotebookId, l.LinkRelativePath })
                    .IsUnique()
                    .HasFilter("[Status] IN (0, 1)")
                    .HasDatabaseName("IX_SharedWorkingFolderLinks_NotebookId_LinkRelativePath_ActiveUnique");
            });

            // ------------------------------------------------------------
            // Teams and project membership (P1)
            // ------------------------------------------------------------
            modelBuilder.Entity<Team>(b =>
            {
                b.HasKey(x => x.Id);
                b.Property(x => x.Name).HasMaxLength(200).IsRequired();

                // CreatedByUser is optional: the built-in System team has no creator user.
                b.HasOne(x => x.CreatedByUser)
                 .WithMany()
                 .HasForeignKey(x => x.CreatedByUserId)
                 .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<TeamMembership>(b =>
            {
                b.HasKey(x => new { x.TeamId, x.UserId });
                b.HasIndex(x => x.UserId)
                 .HasDatabaseName("IX_TeamMemberships_UserId");

                b.HasOne(x => x.Team)
                 .WithMany(t => t.Memberships)
                 .HasForeignKey(x => x.TeamId)
                 .OnDelete(DeleteBehavior.Cascade);

                b.HasOne(x => x.User)
                 .WithMany(u => u.TeamMemberships)
                 .HasForeignKey(x => x.UserId)
                 .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<ProjectUserRole>(b =>
            {
                b.HasKey(x => x.Id);
                b.HasIndex(x => new { x.ProjectId, x.UserId })
                 .IsUnique()
                 .HasDatabaseName("IX_ProjectUserRoles_ProjectId_UserId_Unique");

                b.HasOne(x => x.Project)
                 .WithMany(p => p.ProjectUserRoles)
                 .HasForeignKey(x => x.ProjectId)
                 .OnDelete(DeleteBehavior.Cascade);

                b.HasOne(x => x.User)
                 .WithMany(u => u.ProjectUserRoles)
                 .HasForeignKey(x => x.UserId)
                 .OnDelete(DeleteBehavior.Cascade);

                b.HasOne(x => x.AssignedByUser)
                 .WithMany()
                 .HasForeignKey(x => x.AssignedByUserId)
                 .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<Project>()
                .HasOne(p => p.Team)
                .WithMany(t => t.Projects)
                .HasForeignKey(p => p.TeamId)
                .OnDelete(DeleteBehavior.Restrict);

            if (Database.IsNpgsql()) PostgresModelAdapter.Apply(modelBuilder);
        }

        /// <summary>
        /// Validates message timestamp ordering before saving changes.
        /// Prevents creating messages with newer timestamps when higher sequence numbers already exist in the same turn.
        /// </summary>
        public override int SaveChanges()
            => SaveChangesWithGuards(base.SaveChanges);

        public override int SaveChanges(bool acceptAllChangesOnSuccess)
            => SaveChangesWithGuards(() => base.SaveChanges(acceptAllChangesOnSuccess));

        /// <summary>
        /// Runs the save-time guards exactly once per SaveChanges call. DbContext's
        /// parameterless overloads delegate to the acceptAllChangesOnSuccess overloads
        /// (they are the same logical save), so guarding in every overload used to run
        /// the whole pre-save pass twice. The guard is set and cleared synchronously
        /// around both the guards and the base call, so the nested invocation skips.
        /// </summary>
        private int SaveChangesWithGuards(Func<int> save)
        {
            if (_saveGuardsRunning)
                return save();

            _saveGuardsRunning = true;
            try
            {
                ValidateMessageTimestampOrdering();
                EnforceUtcOnDateTimeProperties();
                return save();
            }
            finally
            {
                _saveGuardsRunning = false;
            }
        }

        private bool _saveGuardsRunning;

        /// <summary>
        /// Validates message timestamp ordering before saving changes.
        /// Prevents creating messages with newer timestamps when higher sequence numbers already exist in the same turn.
        /// </summary>
        public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            // Single override with a default parameter covers both the zero-arg and
            // one-arg async call shapes (they are the same method signature).
            if (_saveGuardsRunning)
                return await base.SaveChangesAsync(cancellationToken);

            _saveGuardsRunning = true;
            try
            {
                ValidateMessageTimestampOrdering();
                EnforceUtcOnDateTimeProperties();
                return await base.SaveChangesAsync(cancellationToken);
            }
            finally
            {
                _saveGuardsRunning = false;
            }
        }

        /// <summary>
        /// Enforces the UTC-at-rest invariant on every DateTime value about to be written.
        /// The store's convention is UTC everywhere (DateTime.UtcNow writes, GETUTCDATE()
        /// column defaults, datetime2 columns) and datetime2 carries no offset, so this
        /// guard is what makes the convention real:
        /// - DateTimeKind.Local is a bug (a local wall-clock value would be stored as if
        ///   it were UTC and read back 0-14 hours off). It is never silently re-mapped;
        ///   SaveChanges throws so the offending write site is fixed.
        /// - DateTimeKind.Unspecified is the shape values arrive in from EF reads and
        ///   JSON parsing; by convention it is a UTC instant and is marked Kind = Utc.
        /// - On Postgres, values are also cut to whole microseconds (timestamptz keeps no
        ///   more; datetime2(7) keeps 100 ns), so the tracked value equals the stored one.
        /// Added entities are scanned fully; Modified entities only for the properties
        /// that actually changed (unrelated stored values are never touched).
        /// </summary>
        private void EnforceUtcOnDateTimeProperties()
        {
            var truncateToMicroseconds = StoresWholeMicroseconds;
            foreach (var entry in ChangeTracker.Entries())
            {
                if (entry.State is not (EntityState.Added or EntityState.Modified))
                    continue;

                foreach (var property in entry.Properties)
                {
                    if (entry.State != EntityState.Added && !property.IsModified)
                        continue;

                    if (property.Metadata.ClrType == typeof(DateTime))
                    {
                        var value = (DateTime)property.CurrentValue!;
                        property.CurrentValue = NormalizeDateTimeToUtc(property.Metadata.Name, value, truncateToMicroseconds);
                    }
                    else if (property.Metadata.ClrType == typeof(DateTime?))
                    {
                        var value = (DateTime?)property.CurrentValue;
                        if (value is not null)
                        {
                            property.CurrentValue = NormalizeDateTimeToUtc(property.Metadata.Name, value.Value, truncateToMicroseconds);
                        }
                    }
                }
            }
        }

        private static DateTime NormalizeDateTimeToUtc(string propertyName, DateTime value, bool truncateToMicroseconds)
        {
            var utc = value.Kind switch
            {
                DateTimeKind.Utc => value,
                DateTimeKind.Unspecified => DateTime.SpecifyKind(value, DateTimeKind.Utc),
                _ => throw new InvalidOperationException(
                    $"Local DateTime '{value:o}' (Kind=Local) in property '{propertyName}': the API stores UTC instants only. " +
                    "Use DateTime.UtcNow (or convert to UTC explicitly) before saving.")
            };
            return truncateToMicroseconds ? PostgresModelAdapter.TruncateToMicroseconds(utc) : utc;
        }

        /// <summary>
        /// True on Postgres, whose timestamptz keeps whole microseconds; SQL Server's datetime2(7) keeps 100 ns ticks.
        /// </summary>
        private bool StoresWholeMicroseconds => _storesWholeMicroseconds ??= Database.IsNpgsql();

        private bool? _storesWholeMicroseconds;

        /// <summary>A DateTime as the database stores it (see <see cref="StoresWholeMicroseconds"/>).</summary>
        private DateTime AtStoredPrecision(DateTime value)
            => StoresWholeMicroseconds ? PostgresModelAdapter.TruncateToMicroseconds(value) : value;

        /// <summary>
        /// Enforces the UTC-at-rest invariant (see <see cref="EnforceUtcOnDateTimeProperties"/>)
        /// for the explicit-acceptAllChangesOnSuccess async overload.
        /// </summary>
        public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
            => SaveChangesWithGuardsAsync(() => base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken));

        /// <summary>
        /// Async twin of <see cref="SaveChangesWithGuards"/>: runs the pre-save guards
        /// once per logical save. DbContext's parameterless SaveChangesAsync delegates
        /// to this overload, so the outer call has usually already validated.
        /// </summary>
        private async Task<int> SaveChangesWithGuardsAsync(Func<Task<int>> save)
        {
            if (_saveGuardsRunning)
                return await save();

            _saveGuardsRunning = true;
            try
            {
                ValidateMessageTimestampOrdering();
                EnforceUtcOnDateTimeProperties();
                return await save();
            }
            finally
            {
                _saveGuardsRunning = false;
            }
        }

        private void ValidateMessageTimestampOrdering()
        {
            var newMessages = ChangeTracker.Entries<NotebookConversationMessage>()
                .Where(e => e.State == Microsoft.EntityFrameworkCore.EntityState.Added)
                .Select(e => e.Entity)
                .ToList();

            if (newMessages.Count == 0)
                return;

            // Conversations being created by THIS save (a conversation copy inserts a
            // whole transcript at once) are exempt from this check. The rule exists to
            // stop a live append from landing ahead of higher-sequence messages already
            // stored in a turn; a brand-new conversation has no stored rows to conflict
            // with, and its rows are copied verbatim from another transcript - including
            // any Created-vs-MessageSequence inversions written before this validator
            // existed, which would otherwise make such conversations uncopyable.
            var conversationsCreatedInThisSave = ChangeTracker
                .Entries<NotebookConversation>()
                .Where(e => e.State == Microsoft.EntityFrameworkCore.EntityState.Added)
                .Select(e => e.Entity.Id)
                .ToHashSet();

            // Group new messages by conversation and turn for efficient checking
            var newMessagesByTurn = newMessages
                .GroupBy(m => new { m.NotebookConversationId, m.TurnIndex })
                .ToList();

            foreach (var turnGroup in newMessagesByTurn)
            {
                var conversationId = turnGroup.Key.NotebookConversationId;
                var turnIndex = turnGroup.Key.TurnIndex;

                if (conversationsCreatedInThisSave.Contains(conversationId))
                {
                    // Bulk import (a conversation copy): every row is new, there are no
                    // existing rows to conflict with, and the batch's own sequence order
                    // is copied verbatim from the source transcript - including any
                    // Created-vs-Sequence inversions that predate this validator. Skip
                    // the turn group entirely; append protection still applies to every
                    // conversation that is not being created by this save.
                    continue;
                }

                var newMessagesInTurn = turnGroup.ToList();

                // Get existing messages in the database for this turn
                var existingMessages = NotebookConversationMessages
                    .AsNoTracking()
                    .Where(m => m.NotebookConversationId == conversationId
                             && m.TurnIndex == turnIndex)
                    .ToList();

                // Check each new message
                foreach (var newMsg in newMessagesInTurn)
                {
                    // Check against existing messages with higher sequence numbers
                    var existingHigherSequence = existingMessages
                        .Where(m => m.MessageSequence > newMsg.MessageSequence)
                        .ToList();

                    // Also check against other new messages in the same batch with higher sequence numbers
                    var newHigherSequence = newMessagesInTurn
                        .Where(m => m != newMsg && m.MessageSequence > newMsg.MessageSequence)
                        .ToList();

                    if (existingHigherSequence.Count > 0 || newHigherSequence.Count > 0)
                    {
                        // Find the minimum Created timestamp of all messages with higher sequence numbers
                        var allHigherSequence = existingHigherSequence.Concat(newHigherSequence).ToList();
                        var minHigherSequenceTimestamp = allHigherSequence.Min(m => m.Created);

                        // If the new message has a newer timestamp than the minimum of higher-sequence messages, it's invalid.
                        // Compared as stored: on Postgres a stored value has lost its sub-microsecond ticks, and so will
                        // this message's (EnforceUtcOnDateTimeProperties runs after this check).
                        if (AtStoredPrecision(newMsg.Created) > AtStoredPrecision(minHigherSequenceTimestamp))
                        {
                            throw new InvalidOperationException(
                                $"Cannot create message with TurnIndex={turnIndex}, MessageSequence={newMsg.MessageSequence}, " +
                                $"Created={newMsg.Created:O} because there are existing messages with higher sequence numbers " +
                                $"(min Created={minHigherSequenceTimestamp:O}) in the same turn. " +
                                $"Message timestamps must respect sequence order within a turn.");
                        }
                    }
                }
            }
        }
    }
} 
