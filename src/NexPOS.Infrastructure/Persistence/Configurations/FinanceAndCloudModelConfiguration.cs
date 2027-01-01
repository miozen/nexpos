using Microsoft.EntityFrameworkCore;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Finance;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.System;

namespace NexPOS.Infrastructure.Persistence.Configurations;

/// <summary>云同步、经营收支账本与云端加密备份配置表映射。</summary>
internal static class FinanceAndCloudModelConfiguration
{
    public static void Configure(
        ModelBuilder modelBuilder,
        DecimalToFixedIntConverter moneyConverter,
        DecimalToFixedIntConverter qtyConverter)
    {
        modelBuilder.Entity<CloudMemberSyncOutbox>(entity =>
        {
            entity.ToTable("cloud_member_sync_outbox");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.MemberId).HasColumnName("member_id").IsRequired();
            entity.HasIndex(x => x.MemberId).IsUnique().HasDatabaseName("uk_cloud_member_sync_outbox_member");
            entity.Property(x => x.Operation).HasColumnName("operation").HasMaxLength(16).IsRequired();
            entity.Property(x => x.SnapshotVersion).HasColumnName("snapshot_version").HasDefaultValue(1L).IsRequired();
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(16).HasDefaultValue(CloudMemberSyncOutbox.StatusPending).IsRequired();
            entity.Property(x => x.RetryCount).HasColumnName("retry_count").HasDefaultValue(0).IsRequired();
            entity.Property(x => x.NextRetryAt).HasColumnName("next_retry_at").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.ProcessingAt).HasColumnName("processing_at").HasColumnType("TEXT");
            entity.Property(x => x.LastError).HasColumnName("last_error").HasMaxLength(500);
            entity.Property(x => x.SentAt).HasColumnName("sent_at").HasColumnType("TEXT");
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.UpdateTime).HasColumnName("update_time").HasColumnType("TEXT").IsRequired();
            entity.HasIndex(x => new { x.Status, x.NextRetryAt, x.Id }).HasDatabaseName("idx_cloud_member_sync_outbox_dispatch");
            entity.HasIndex(x => new { x.Status, x.ProcessingAt }).HasDatabaseName("idx_cloud_member_sync_outbox_processing");
        });

        modelBuilder.Entity<CloudMemberSyncBootstrap>(entity =>
        {
            entity.ToTable("cloud_member_sync_bootstrap");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(16).HasDefaultValue(CloudMemberSyncBootstrap.StatusPending).IsRequired();
            entity.HasIndex(x => x.Status).HasDatabaseName("idx_cloud_member_sync_bootstrap_status");
            entity.Property(x => x.CursorMemberId).HasColumnName("cursor_member_id").HasDefaultValue(0L).IsRequired();
            entity.Property(x => x.TotalEnqueued).HasColumnName("total_enqueued").HasDefaultValue(0L).IsRequired();
            entity.Property(x => x.StartedAt).HasColumnName("started_at").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.CompletedAt).HasColumnName("completed_at").HasColumnType("TEXT");
            entity.Property(x => x.UpdateTime).HasColumnName("update_time").HasColumnType("TEXT").IsRequired();
        });

        modelBuilder.Entity<CloudMemberSyncConfig>(entity =>
        {
            entity.ToTable("cloud_member_sync_config");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(x => x.Enabled).HasColumnName("enabled").HasDefaultValue(false).IsRequired();
            entity.Property(x => x.Endpoint).HasColumnName("endpoint").HasMaxLength(255);
            entity.Property(x => x.StoreId).HasColumnName("store_id").HasMaxLength(64).HasDefaultValue(CloudMemberSyncConfig.DefaultStoreId).IsRequired();
            entity.Property(x => x.SigningSecretBase64).HasColumnName("signing_secret_base64").HasMaxLength(512);
            entity.Property(x => x.SearchHmacSecretBase64).HasColumnName("search_hmac_secret_base64").HasMaxLength(512);
            entity.Property(x => x.InitialBackfillBatchSize).HasColumnName("initial_backfill_batch_size").HasDefaultValue(CloudMemberSyncConfig.DefaultBackfillBatchSize).IsRequired();
            entity.Property(x => x.UpdateTime).HasColumnName("update_time").HasColumnType("TEXT").IsRequired();
        });

        modelBuilder.Entity<OperatingCategory>(entity =>
        {
            entity.ToTable("operating_category");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.Name).HasColumnName("name").HasMaxLength(64).IsRequired();
            entity.Property(x => x.Direction).HasColumnName("direction").HasMaxLength(16).IsRequired();
            entity.Property(x => x.IsSystem).HasColumnName("is_system").HasDefaultValue(false).IsRequired();
            entity.Property(x => x.IsFixedMonthly).HasColumnName("is_fixed_monthly").HasDefaultValue(false).IsRequired();
            entity.Property(x => x.Sort).HasColumnName("sort").HasDefaultValue(0).IsRequired();
            entity.Property(x => x.Enabled).HasColumnName("enabled").HasDefaultValue(true).IsRequired();
            entity.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("TEXT").IsRequired();
            entity.HasIndex(x => new { x.Direction, x.Name }).IsUnique().HasDatabaseName("uk_operating_category_dir_name");
        });

        modelBuilder.Entity<OperatingEntry>(entity =>
        {
            entity.ToTable("operating_entry", table =>
            {
                table.HasCheckConstraint("ck_operating_entry_amount_pos", "amount > 0");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.BusinessDate).HasColumnName("business_date").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.Direction).HasColumnName("direction").HasMaxLength(16).IsRequired();
            entity.Property(x => x.CategoryId).HasColumnName("category_id").IsRequired();
            entity.Property(x => x.CategoryName).HasColumnName("category_name").HasMaxLength(64).IsRequired();
            entity.Property(x => x.Amount).HasColumnName("amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.PayMethod).HasColumnName("pay_method").HasMaxLength(32).IsRequired();
            entity.Property(x => x.Summary).HasColumnName("summary").HasMaxLength(120).IsRequired();
            entity.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(500);
            entity.Property(x => x.OperatorName).HasColumnName("operator_name").HasMaxLength(64).IsRequired();
            entity.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("TEXT").IsRequired();
            entity.HasIndex(x => new { x.BusinessDate, x.Direction }).HasDatabaseName("idx_operating_entry_date_dir");
            entity.HasIndex(x => x.CategoryId).HasDatabaseName("idx_operating_entry_category");
        });

        modelBuilder.Entity<CloudBackupConfig>(entity =>
        {
            entity.ToTable("cloud_backup_config");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.Enabled).HasColumnName("enabled").HasDefaultValue(false).IsRequired();
            entity.Property(x => x.Protocol).HasColumnName("protocol").HasMaxLength(16).HasDefaultValue(CloudBackupConfig.ProtocolWebDav).IsRequired();
            entity.Property(x => x.Endpoint).HasColumnName("endpoint").HasMaxLength(500).IsRequired();
            entity.Property(x => x.BucketName).HasColumnName("bucket_name").HasMaxLength(128).IsRequired();
            entity.Property(x => x.KeyPrefix).HasColumnName("key_prefix").HasMaxLength(128).IsRequired();
            entity.Property(x => x.AccessKeyId).HasColumnName("access_key_id").HasMaxLength(256).IsRequired();
            entity.Property(x => x.SecretAccessKey).HasColumnName("secret_access_key").HasMaxLength(512).IsRequired();
            entity.Property(x => x.EncryptionPassphrase).HasColumnName("encryption_passphrase").HasMaxLength(512).IsRequired();
            entity.Property(x => x.RetentionCount).HasColumnName("retention_count").HasDefaultValue(30).IsRequired();
            entity.Property(x => x.LastSuccessAtUtc).HasColumnName("last_success_at_utc").HasColumnType("TEXT");
            entity.Property(x => x.LastUploadedFileName).HasColumnName("last_uploaded_file_name").HasMaxLength(255);
            entity.Property(x => x.LastError).HasColumnName("last_error").HasMaxLength(500);
            entity.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("TEXT").IsRequired();
        });
    }
}