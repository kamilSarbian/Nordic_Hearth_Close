using Microsoft.EntityFrameworkCore;
using NordicHearthClose.Api.Domain;

namespace NordicHearthClose.Api.Data;

public sealed class CloseDbContext(DbContextOptions<CloseDbContext> options) : DbContext(options)
{
    public const string EventIdUniqueIndex = "ux_sales_transactions_event_id";
    public const string PaymentIdUniqueIndex = "ux_sales_transactions_payment_id";

    public DbSet<SalesTransaction> SalesTransactions => Set<SalesTransaction>();

    public DbSet<SalesTransactionLine> SalesTransactionLines => Set<SalesTransactionLine>();

    public DbSet<BusinessDayClose> BusinessDayCloses => Set<BusinessDayClose>();

    public DbSet<DemoInstance> DemoInstances => Set<DemoInstance>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SalesTransaction>(entity =>
        {
            entity.ToTable("sales_transactions", table =>
            {
                table.HasCheckConstraint("ck_sales_transactions_total_amount_positive", "total_amount > 0");
                table.HasCheckConstraint("ck_sales_transactions_currency", "currency = 'NOK'");
                table.HasCheckConstraint(
                    "ck_sales_transactions_order_type",
                    "order_type IN ('dine_in', 'takeaway')");
                table.HasCheckConstraint(
                    "ck_sales_transactions_payload_sha256_format",
                    "payload_sha256 ~ '^[0-9a-f]{64}$'");
            });

            entity.HasKey(t => t.Id).HasName("pk_sales_transactions");
            entity.Property(t => t.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(t => t.EventId).HasColumnName("event_id");
            entity.Property(t => t.PaymentId).HasColumnName("payment_id");
            entity.Property(t => t.PayloadSha256).HasColumnName("payload_sha256").HasMaxLength(64).IsFixedLength();
            entity.Property(t => t.PublicOrderNumber).HasColumnName("public_order_number").HasMaxLength(16);
            entity.Property(t => t.OrderType).HasColumnName("order_type").HasMaxLength(16);
            entity.Property(t => t.Currency).HasColumnName("currency").HasMaxLength(3).IsFixedLength();
            entity.Property(t => t.TotalAmount).HasColumnName("total_amount");
            entity.Property(t => t.PaymentProvider).HasColumnName("payment_provider").HasMaxLength(32);
            entity.Property(t => t.OccurredAt).HasColumnName("occurred_at");
            entity.Property(t => t.SucceededAt).HasColumnName("succeeded_at");
            entity.Property(t => t.BusinessDate).HasColumnName("business_date");
            entity.Property(t => t.ReceivedAt).HasColumnName("received_at");
            entity.Property(t => t.ReceivedAfterClose).HasColumnName("received_after_close").HasDefaultValue(false);
            entity.Property(t => t.ZReportNumber).HasColumnName("z_report_number");
            entity.HasIndex(t => t.ZReportNumber).HasDatabaseName("ix_sales_transactions_z_report_number");
            entity.HasOne<BusinessDayClose>()
                .WithMany()
                .HasForeignKey(t => t.ZReportNumber)
                .HasPrincipalKey(c => c.ReportNumber)
                .HasConstraintName("fk_sales_transactions_business_day_closes_z_report_number")
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(t => t.EventId).IsUnique().HasDatabaseName(EventIdUniqueIndex);
            entity.HasIndex(t => t.PaymentId).IsUnique().HasDatabaseName(PaymentIdUniqueIndex);
            entity.HasIndex(t => new { t.BusinessDate, t.SucceededAt })
                .HasDatabaseName("ix_sales_transactions_business_date_succeeded_at");
            entity.HasIndex(t => t.PublicOrderNumber).HasDatabaseName("ix_sales_transactions_public_order_number");

            entity.HasMany(t => t.Lines)
                .WithOne()
                .HasForeignKey(l => l.SalesTransactionId)
                .HasConstraintName("fk_sales_transaction_lines_sales_transactions")
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SalesTransactionLine>(entity =>
        {
            entity.ToTable("sales_transaction_lines", table =>
            {
                table.HasCheckConstraint("ck_sales_transaction_lines_position_nonnegative", "position >= 0");
                table.HasCheckConstraint("ck_sales_transaction_lines_quantity_range", "quantity BETWEEN 1 AND 99");
                table.HasCheckConstraint("ck_sales_transaction_lines_unit_price_positive", "unit_price_amount > 0");
                table.HasCheckConstraint(
                    "ck_sales_transaction_lines_line_total_matches",
                    "line_total_amount = unit_price_amount * quantity");
                table.HasCheckConstraint(
                    "ck_sales_transaction_lines_vat_rate_bps_range",
                    "vat_rate_bps BETWEEN 0 AND 10000");
                table.HasCheckConstraint(
                    "ck_sales_transaction_lines_vat_plus_net_equals_total",
                    "vat_amount + net_amount = line_total_amount");
            });

            entity.HasKey(l => l.Id).HasName("pk_sales_transaction_lines");
            entity.Property(l => l.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(l => l.SalesTransactionId).HasColumnName("sales_transaction_id");
            entity.Property(l => l.Position).HasColumnName("position");
            entity.Property(l => l.Category).HasColumnName("category").HasMaxLength(120);
            entity.Property(l => l.Name).HasColumnName("name").HasMaxLength(120);
            entity.Property(l => l.Quantity).HasColumnName("quantity");
            entity.Property(l => l.UnitPriceAmount).HasColumnName("unit_price_amount");
            entity.Property(l => l.LineTotalAmount).HasColumnName("line_total_amount");
            entity.Property(l => l.VatRateBps).HasColumnName("vat_rate_bps");
            entity.Property(l => l.VatAmount).HasColumnName("vat_amount");
            entity.Property(l => l.NetAmount).HasColumnName("net_amount");

            entity.HasIndex(l => new { l.SalesTransactionId, l.Position })
                .IsUnique()
                .HasDatabaseName("ux_sales_transaction_lines_transaction_position");
        });

        modelBuilder.Entity<BusinessDayClose>(entity =>
        {
            entity.ToTable("business_day_closes", table =>
            {
                table.HasCheckConstraint("ck_business_day_closes_report_number_positive", "report_number > 0");
                table.HasCheckConstraint("ck_business_day_closes_transaction_count_nonnegative", "transaction_count >= 0");
                table.HasCheckConstraint("ck_business_day_closes_gross_total_nonnegative", "gross_total >= 0");
                table.HasCheckConstraint("ck_business_day_closes_closed_by", "closed_by IN ('manual', 'auto')");
            });

            entity.HasKey(c => c.Id).HasName("pk_business_day_closes");
            entity.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(c => c.BusinessDate).HasColumnName("business_date");
            entity.Property(c => c.ReportNumber).HasColumnName("report_number");
            entity.Property(c => c.ClosedAt).HasColumnName("closed_at");
            entity.Property(c => c.ClosedBy).HasColumnName("closed_by").HasMaxLength(6);
            entity.Property(c => c.TransactionCount).HasColumnName("transaction_count");
            entity.Property(c => c.GrossTotal).HasColumnName("gross_total");
            entity.Property(c => c.ReportJson).HasColumnName("report").HasColumnType("json");

            entity.HasIndex(c => c.BusinessDate).IsUnique().HasDatabaseName("ux_business_day_closes_business_date");
            // Alternate key: unique and the FK target of sales_transactions.z_report_number.
            entity.HasAlternateKey(c => c.ReportNumber).HasName("ak_business_day_closes_report_number");
        });

        modelBuilder.Entity<DemoInstance>(entity =>
        {
            entity.ToTable("demo_instance", table =>
                table.HasCheckConstraint("ck_demo_instance_single_row", "id = 1"));
            entity.HasKey(d => d.Id).HasName("pk_demo_instance");
            entity.Property(d => d.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(d => d.LastResetAt).HasColumnName("last_reset_at");
        });
    }
}
