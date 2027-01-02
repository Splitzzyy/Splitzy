using Microsoft.EntityFrameworkCore;

namespace splitzy_dotnet.Models;

public partial class SplitzyContext : DbContext
{
    public SplitzyContext()
    {
    }

    public SplitzyContext(DbContextOptions<SplitzyContext> options)
        : base(options)
    {
    }

    public virtual DbSet<ActivityLog> ActivityLogs { get; set; }

    public virtual DbSet<Expense> Expenses { get; set; }

    public virtual DbSet<ExpenseSplit> ExpenseSplits { get; set; }

    public virtual DbSet<ExpensePayer> ExpensePayers { get; set; }

    public virtual DbSet<Group> Groups { get; set; }

    public virtual DbSet<GroupMember> GroupMembers { get; set; }

    public virtual DbSet<Settlement> Settlements { get; set; }

    public virtual DbSet<User> Users { get; set; }

    public DbSet<GroupBalance> GroupBalances { get; set; }

    public virtual DbSet<GroupInvite> GroupInvites { get; set; }

    public DbSet<GroupInviteLink> GroupInviteLinks { get; set; }

    public DbSet<RefreshToken> RefreshTokens { get; set; }
    public virtual DbSet<EmailVerification> EmailVerifications { get; set; }

    public DbSet<IdempotencyKey> IdempotencyKeys { get; set; }

    public DbSet<PushDevice> PushDevices { get; set; }

    public DbSet<NotificationSettings> NotificationSettings { get; set; }

    /// <summary>The value at that place in a jsonb column as text, null if there is none. The database reads it, so the rest isn't loaded.</summary>
    public static string? JsonText(string? json, string key) => JsonText(json, key, null);

    /// <inheritdoc cref="JsonText(string?, string)"/>
    public static string? JsonText(string? json, string key, string? inner)
    {
        // Only for the in-memory provider of the tests
        var value = json == null ? null : System.Text.Json.Nodes.JsonNode.Parse(json)?[key];
        return (inner == null ? value : value?[inner])?.ToString();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        foreach (var arguments in new Type[][] { [typeof(string), typeof(string)], [typeof(string), typeof(string), typeof(string)] })
            modelBuilder.HasDbFunction(typeof(SplitzyContext).GetMethod(nameof(JsonText), arguments)!)
                .HasName("jsonb_extract_path_text").IsBuiltIn().HasParameter("json").HasStoreType("jsonb");

        modelBuilder.Entity<EmailVerification>(entity =>
        {
            entity.ToTable("email_verifications");

            entity.HasKey(e => e.Id)
                  .HasName("email_verifications_pkey");

            entity.Property(e => e.Id)
                  .HasColumnName("id");

            entity.Property(e => e.UserId)
                  .HasColumnName("user_id");

            entity.Property(e => e.Token)
                  .IsRequired()
                  .HasMaxLength(200)
                  .HasColumnName("token");

            entity.Property(e => e.ExpiresAt)
                  .HasColumnType("timestamp with time zone")
                  .HasColumnName("expires_at");

            entity.Property(e => e.IsUsed)
                  .HasDefaultValue(false)
                  .HasColumnName("is_used");

            entity.Property(e => e.CreatedAt)
                  .HasDefaultValueSql("CURRENT_TIMESTAMP")
                  .HasColumnType("timestamp with time zone")
                  .HasColumnName("created_at");

            entity.HasIndex(e => e.Token)
                  .IsUnique();

            entity.HasOne(e => e.User)
                  .WithMany() // no navigation required
                  .HasForeignKey(e => e.UserId)
                  .OnDelete(DeleteBehavior.Cascade)
                  .HasConstraintName("email_verifications_user_id_fkey");
        });

        modelBuilder.Entity<IdempotencyKey>(entity =>
        {
            entity.ToTable("idempotency_keys");

            entity.HasKey(e => new { e.UserId, e.Key }).HasName("idempotency_keys_pkey");

            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.Key)
                .HasMaxLength(100)
                .HasColumnName("key");
            entity.Property(e => e.RequestHash)
                .HasMaxLength(64)
                .HasColumnName("request_hash");
            entity.Property(e => e.StatusCode).HasColumnName("status_code");
            entity.Property(e => e.ResponseBody).HasColumnName("response_body");
            entity.Property(e => e.ResponseContentType)
                .HasMaxLength(100)
                .HasColumnName("response_content_type");
            entity.Property(e => e.CreatedAt)
                .HasColumnType("timestamp with time zone")
                .HasColumnName("created_at");

            entity.HasIndex(e => e.CreatedAt);

            entity.HasOne<User>().WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("idempotency_keys_user_id_fkey");
        });

        modelBuilder.Entity<RefreshToken>(entity =>
        {
            entity.ToTable("refresh_tokens");

            entity.HasKey(rt => rt.Id);

            entity.HasOne(rt => rt.User)
                  .WithMany(u => u.RefreshTokens)
                  .HasForeignKey(rt => rt.UserId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(rt => rt.TokenHash).IsUnique();
            entity.HasIndex(rt => rt.UserId);

            entity.Property(rt => rt.TokenHash)
                  .IsRequired()
                  .HasMaxLength(500);

            entity.Property(rt => rt.IsRevoked)
                  .HasDefaultValue(false);

            entity.Property(rt => rt.CreatedAt)
                  .HasColumnType("timestamp with time zone")
                  .HasDefaultValueSql("CURRENT_TIMESTAMP");

            entity.Property(rt => rt.ExpiresAt)
                  .HasColumnType("timestamp with time zone");
        });

        modelBuilder.Entity<GroupInvite>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("group_invites_pkey");

            entity.ToTable("group_invites");

            entity.Property(e => e.Id).HasColumnName("id");

            entity.Property(e => e.GroupId).HasColumnName("group_id");

            entity.Property(e => e.Email)
                .HasMaxLength(150)
                .HasColumnName("email");

            entity.Property(e => e.InvitedAt)
                .HasDefaultValueSql("CURRENT_TIMESTAMP")
                .HasColumnType("timestamp without time zone")
                .HasColumnName("invited_at");

            entity.Property(e => e.Accepted)
                .HasDefaultValue(false)
                .HasColumnName("accepted");

            entity.HasOne(d => d.Group)
                .WithMany(p => p.GroupInvites)
                .HasForeignKey(d => d.GroupId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("group_invites_group_id_fkey");
        });

        modelBuilder.Entity<GroupInviteLink>(entity =>
        {
            entity.HasKey(e => e.GroupId).HasName("group_invite_links_pkey"); // one link per group

            entity.ToTable("group_invite_links", t =>
            {
                t.HasCheckConstraint("group_invite_links_use_count_not_negative", "use_count >= 0");
                t.HasCheckConstraint("group_invite_links_max_uses_positive", "max_uses > 0"); // null passes: no limit
            });

            entity.HasIndex(e => e.TokenHash, "group_invite_links_token_hash_key").IsUnique();
            entity.HasIndex(e => e.CreatedByUserId, "ix_group_invite_links_created_by");

            entity.Property(e => e.GroupId).ValueGeneratedNever().HasColumnName("group_id");
            entity.Property(e => e.LinkId).HasColumnName("link_id");
            entity.Property(e => e.TokenHash).HasMaxLength(64).HasColumnName("token_hash");
            entity.Property(e => e.CreatedByUserId).HasColumnName("created_by");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.ExpiresAt).HasColumnName("expires_at");
            entity.Property(e => e.MaxUses).HasColumnName("max_uses");
            entity.Property(e => e.UseCount).HasColumnName("use_count");
            entity.Property(e => e.DisabledAt).HasColumnName("disabled_at");

            entity.HasQueryFilter(e => e.Group.DeletedAt == null);

            entity.HasOne(e => e.Group).WithOne()
                .HasForeignKey<GroupInviteLink>(e => e.GroupId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("group_invite_links_group_id_fkey");
            entity.HasOne<User>().WithMany()
                .HasForeignKey(e => e.CreatedByUserId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("group_invite_links_created_by_fkey");
        });

        modelBuilder.Entity<GroupBalance>(entity =>
        {
            entity.ToTable("group_balances");

            entity.HasKey(e => new { e.GroupId, e.UserId })
                  .HasName("group_balances_pkey");

            entity.Property(e => e.GroupId)
                  .HasColumnName("group_id");

            entity.Property(e => e.UserId)
                  .HasColumnName("user_id");

            entity.Property(e => e.NetBalance)
                  .HasPrecision(10, 2)
                  .HasColumnName("net_balance");

            entity.HasOne(e => e.Group)
                  .WithMany()
                  .HasForeignKey(e => e.GroupId)
                  .OnDelete(DeleteBehavior.Cascade)
                  .HasConstraintName("group_balances_group_id_fkey");

            entity.HasOne(e => e.User)
                  .WithMany()
                  .HasForeignKey(e => e.UserId)
                  .HasConstraintName("group_balances_user_id_fkey");
        });

        modelBuilder.Entity<ActivityLog>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("activity_log_pkey");

            entity.ToTable("activity_log");

            entity.HasIndex(e => e.ExpenseRef).HasFilter("expense_ref IS NOT NULL");

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.ActionType)
                .HasMaxLength(50)
                .HasColumnName("action_type");
            entity.Property(e => e.Amount)
                .HasPrecision(10, 2)
                .HasColumnName("amount");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("CURRENT_TIMESTAMP")
                .HasColumnType("timestamp without time zone")
                .HasColumnName("created_at");
            entity.Property(e => e.Description).HasColumnName("description");
            entity.Property(e => e.ExpenseId).HasColumnName("expense_id");
            entity.Property(e => e.ExpenseRef).HasColumnName("expense_ref");
            entity.Property(e => e.Details).HasColumnName("details").HasColumnType("jsonb");
            entity.Property(e => e.GroupId).HasColumnName("group_id");
            entity.Property(e => e.UserId).HasColumnName("user_id");

            entity.HasOne(d => d.Expense).WithMany(p => p.ActivityLogs)
                .HasForeignKey(d => d.ExpenseId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("activity_log_expense_id_fkey");

            entity.HasOne(d => d.Group).WithMany(p => p.ActivityLogs)
                .HasForeignKey(d => d.GroupId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("activity_log_group_id_fkey");

            entity.HasOne(d => d.User).WithMany(p => p.ActivityLogs)
                .HasForeignKey(d => d.UserId)
                .HasConstraintName("activity_log_user_id_fkey");
        });

        modelBuilder.Entity<Expense>(entity =>
        {
            entity.HasKey(e => e.ExpenseId).HasName("expenses_pkey");

            entity.ToTable("expenses");

            entity.Property(e => e.ExpenseId).HasColumnName("expense_id");
            entity.Property(e => e.Amount)
                .HasPrecision(10, 2)
                .HasColumnName("amount");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("CURRENT_TIMESTAMP")
                .HasColumnType("timestamp without time zone")
                .HasColumnName("created_at");
            entity.Property(e => e.ExpenseDate).HasColumnName("expense_date");
            entity.Property(e => e.GroupId).HasColumnName("group_id");
            entity.Property(e => e.Name)
                .HasMaxLength(255)
                .HasColumnName("name");
            entity.Property(e => e.Note)
                .HasMaxLength(Expense.MaxNoteLength)
                .HasColumnName("note");
            entity.Property(e => e.PaidByUserId).HasColumnName("paid_by_user_id");
            entity.Property(e => e.SplitPer)
                .HasColumnType("jsonb")
                .HasColumnName("split_per");

            entity.HasOne(d => d.Group).WithMany(p => p.Expenses)
                .HasForeignKey(d => d.GroupId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("expenses_group_id_fkey");

            entity.HasOne(d => d.PaidByUser).WithMany(p => p.Expenses)
                .HasForeignKey(d => d.PaidByUserId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("expenses_paid_by_user_id_fkey");
        });

        modelBuilder.Entity<ExpenseSplit>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("expense_splits_pkey");

            entity.ToTable("expense_splits");

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.ExpenseId).HasColumnName("expense_id");
            entity.Property(e => e.OwedAmount)
                .HasPrecision(10, 2)
                .HasColumnName("owed_amount");
            entity.Property(e => e.UserId).HasColumnName("user_id");

            entity.HasOne(d => d.Expense).WithMany(p => p.ExpenseSplits)
                .HasForeignKey(d => d.ExpenseId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("expense_splits_expense_id_fkey");

            entity.HasOne(d => d.User).WithMany(p => p.ExpenseSplits)
                .HasForeignKey(d => d.UserId)
                .HasConstraintName("expense_splits_user_id_fkey");
        });

        modelBuilder.Entity<ExpensePayer>(entity =>
        {
            entity.HasKey(e => new { e.ExpenseId, e.UserId }).HasName("expense_payers_pkey");

            entity.ToTable("expense_payers", t =>
                t.HasCheckConstraint("expense_payers_paid_amount_positive", "paid_amount > 0"));

            entity.HasIndex(e => e.UserId, "ix_expense_payers_user_id");

            entity.Property(e => e.ExpenseId).HasColumnName("expense_id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.PaidAmount)
                .HasPrecision(10, 2)
                .HasColumnName("paid_amount");

            entity.HasOne(d => d.Expense).WithMany(p => p.Payers)
                .HasForeignKey(d => d.ExpenseId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("expense_payers_expense_id_fkey");

            entity.HasOne(d => d.User).WithMany(p => p.ExpensePayments)
                .HasForeignKey(d => d.UserId)
                .HasConstraintName("expense_payers_user_id_fkey");
        });

        modelBuilder.Entity<Group>(entity =>
        {
            entity.HasKey(e => e.GroupId).HasName("groups_pkey");

            entity.ToTable("groups", t => t.HasCheckConstraint("groups_currency_code", "currency ~ '^[A-Z]{3}$'"));

            entity.HasIndex(e => e.CreatedByUserId, "ix_groups_created_by_user_id");

            // Deleted groups: nobody is a member of one, and everything in a group is only reached through the membership
            entity.HasQueryFilter(e => e.DeletedAt == null);
            entity.Property(e => e.DeletedAt)
                .HasColumnType("timestamp without time zone")
                .HasColumnName("deleted_at");

            entity.Property(e => e.Currency)
                .HasMaxLength(3)
                .HasDefaultValue("INR")
                .HasColumnName("currency");

            entity.Property(e => e.GroupId).HasColumnName("group_id");
            entity.Property(e => e.CreatedByUserId).HasColumnName("created_by_user_id");
            entity.HasOne<User>().WithMany()
                .HasForeignKey(e => e.CreatedByUserId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("groups_created_by_user_id_fkey");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("CURRENT_TIMESTAMP")
                .HasColumnType("timestamp without time zone")
                .HasColumnName("created_at");
            entity.Property(e => e.Name)
                .HasMaxLength(100)
                .HasColumnName("name");
        });

        modelBuilder.Entity<PushDevice>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("push_devices_pkey");

            entity.ToTable("push_devices");

            entity.HasIndex(e => e.InstallationId, "push_devices_installation_id_key").IsUnique();
            entity.HasIndex(e => e.Token, "push_devices_token_key").IsUnique();
            entity.HasIndex(e => e.UserId, "ix_push_devices_user_id");

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.InstallationId).HasColumnName("installation_id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
            // A delete or update of a row whose token changed meanwhile fails instead of touching the new token
            entity.Property(e => e.Token)
                .HasMaxLength(1024)
                .IsConcurrencyToken()
                .HasColumnName("token");

            entity.HasOne(d => d.User).WithMany()
                .HasForeignKey(d => d.UserId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("push_devices_user_id_fkey");
        });

        modelBuilder.Entity<NotificationSettings>(entity =>
        {
            entity.HasKey(e => e.UserId).HasName("notification_settings_pkey");

            entity.ToTable("notification_settings");

            entity.Property(e => e.UserId)
                .ValueGeneratedNever()
                .HasColumnName("user_id");
            entity.Property(e => e.Expenses).HasColumnName("expenses");
            entity.Property(e => e.Settlements).HasColumnName("settlements");
            entity.Property(e => e.Groups).HasColumnName("groups");
            entity.Property(e => e.Reminders).HasColumnName("reminders");

            entity.HasOne(d => d.User).WithOne()
                .HasForeignKey<NotificationSettings>(d => d.UserId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("notification_settings_user_id_fkey");
        });

        modelBuilder.Entity<GroupMember>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("group_members_pkey");

            entity.ToTable("group_members");

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.GroupId).HasColumnName("group_id");
            entity.Property(e => e.JoinedAt)
                .HasDefaultValueSql("CURRENT_TIMESTAMP")
                .HasColumnType("timestamp without time zone")
                .HasColumnName("joined_at");
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.NotificationsMuted).HasColumnName("notifications_muted");

            entity.HasQueryFilter(e => e.Group.DeletedAt == null);

            // A user is a member of a group at most once
            entity.HasIndex(e => new { e.GroupId, e.UserId })
                .IsUnique()
                .HasDatabaseName("group_members_group_id_user_id_key");

            entity.HasOne(d => d.Group).WithMany(p => p.GroupMembers)
                .HasForeignKey(d => d.GroupId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("group_members_group_id_fkey");

            entity.HasOne(d => d.User).WithMany(p => p.GroupMembers)
                .HasForeignKey(d => d.UserId)
                .HasConstraintName("group_members_user_id_fkey");
        });

        modelBuilder.Entity<Settlement>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("settlements_pkey");

            entity.ToTable("settlements");

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Amount)
                .HasPrecision(10, 2)
                .HasColumnName("amount");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("CURRENT_TIMESTAMP")
                .HasColumnType("timestamp without time zone")
                .HasColumnName("created_at");
            entity.Property(e => e.GroupId).HasColumnName("group_id");
            entity.Property(e => e.PaidBy).HasColumnName("paid_by");
            entity.Property(e => e.PaidTo).HasColumnName("paid_to");
            entity.Property(e => e.RecordedBy).HasColumnName("recorded_by");

            entity.HasOne(d => d.Group).WithMany(p => p.Settlements)
                .HasForeignKey(d => d.GroupId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("settlements_group_id_fkey");

            entity.HasOne(d => d.PaidByNavigation)
                .WithMany(p => p.SettlementPaidByNavigations)
                .HasForeignKey(d => d.PaidBy)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("settlements_paid_by_fkey");

            entity.HasOne(d => d.PaidToNavigation)
                .WithMany(p => p.SettlementPaidToNavigations)
                .HasForeignKey(d => d.PaidTo)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("settlements_paid_to_fkey");

            entity.HasOne(d => d.RecordedByNavigation)
                .WithMany()
                .HasForeignKey(d => d.RecordedBy)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("settlements_recorded_by_fkey");
        });

        modelBuilder.Entity<User>(entity =>
        {
            entity.HasKey(e => e.UserId).HasName("users_pkey");

            entity.ToTable("users");

            entity.HasIndex(e => e.Email, "users_email_key").IsUnique();

            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("CURRENT_TIMESTAMP")
                .HasColumnType("timestamp without time zone")
                .HasColumnName("created_at");
            entity.Property(e => e.Email)
                .HasMaxLength(150)
                .HasColumnName("email");
            entity.Property(e => e.Name)
                .HasMaxLength(100)
                .HasColumnName("name");
            // Concurrency token: a write based on a stale password hash (e.g. a login rehash racing a
            // password reset, or two resets with the same link) fails instead of overwriting the newer one.
            entity.Property(e => e.PasswordHash).HasColumnName("password_hash").IsConcurrencyToken();
            entity.Property(e => e.SessionsRevokedAt)
                .HasColumnType("timestamp without time zone")
                .HasColumnName("sessions_revoked_at");
            // No DB default: EF omits a bool equal to its CLR default (false) on insert,
            // so a default of true would silently mark every new user verified.
            entity.Property(e => e.IsEmailVerified)
                .HasColumnName("is_email_verified");
            entity.Property(e => e.IsRegistered)
                .HasColumnName("is_registered");
        });

        OnModelCreatingPartial(modelBuilder);
    }

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder);
}
