using Microsoft.EntityFrameworkCore;
namespace ParkingSystem.Server.Models;
public partial class ParkingManagementContext
{
    public virtual DbSet<SubscriptionPlan> SubscriptionPlans { get; set; }
    public virtual DbSet<CustomerSubscription> CustomerSubscriptions
    {
        get;
        set;
    }
    public virtual DbSet<PaymentTransaction> PaymentTransactions
    {
        get; set;
    }
    partial void OnModelCreatingPartial(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SubscriptionPlan>(entity =>
        {
            entity.ToTable("SubscriptionPlan");
            entity.HasKey(e => e.PlanId);
            entity.Property(e => e.PlanId).HasColumnName("PlanID");
            entity.Property(e => e.PlanName).HasMaxLength(100);
            entity.Property(e => e.VehicleType).HasMaxLength(50);
            entity.Property(e => e.Price).HasColumnType("decimal(10, 2)");
            entity.Property(e => e.Description).HasMaxLength(500);
            entity.Property(e => e.CreatedDate).HasColumnType("datetime");
            entity.Property(e => e.UpdatedDate).HasColumnType("datetime");
        });
        modelBuilder.Entity<CustomerSubscription>(entity =>
        {
            entity.ToTable("CustomerSubscription");
            entity.HasKey(e => e.SubscriptionId);
            entity.Property(e =>
            e.SubscriptionId).HasColumnName("SubscriptionID");
            entity.Property(e => e.CustomerId).HasColumnName("CustomerID");
            entity.Property(e => e.VehicleId).HasColumnName("VehicleID");
            entity.Property(e => e.PlanId).HasColumnName("PlanID");
            entity.Property(e => e.PricePaid).HasColumnType("decimal(10,2)");
        entity.Property(e => e.Status).HasMaxLength(20);
            entity.Property(e => e.Note).HasMaxLength(500);
            entity.Property(e => e.StartDate).HasColumnType("datetime");
            entity.Property(e => e.EndDate).HasColumnType("datetime");
            entity.Property(e => e.CreatedDate).HasColumnType("datetime");
            entity.Property(e => e.ActivatedDate).HasColumnType("datetime");
            entity.Property(e => e.CancelledDate).HasColumnType("datetime");
            entity.HasOne(d => d.Customer).WithMany()
            .HasForeignKey(d => d.CustomerId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_CustomerSubscription_Customer");
            entity.HasOne(d => d.Vehicle).WithMany()
            .HasForeignKey(d => d.VehicleId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_CustomerSubscription_Vehicle");
            entity.HasOne(d => d.Plan).WithMany(p => p.CustomerSubscriptions)
.HasForeignKey(d => d.PlanId)
.OnDelete(DeleteBehavior.NoAction)
.HasConstraintName("FK_CustomerSubscription_Plan");
        });
        modelBuilder.Entity<PaymentTransaction>(entity =>
        {
            entity.ToTable("PaymentTransaction");
            entity.HasKey(e => e.TransactionId);
            entity.HasIndex(e => e.TxnRef).IsUnique();
            entity.Property(e =>
            e.TransactionId).HasColumnName("TransactionID");
            entity.Property(e =>
            e.SubscriptionId).HasColumnName("SubscriptionID");
            entity.Property(e => e.TxnRef).HasMaxLength(50).IsUnicode(false);
            entity.Property(e => e.Amount).HasColumnType("decimal(10, 2)");
            entity.Property(e => e.Provider).HasMaxLength(20);
            entity.Property(e => e.Status).HasMaxLength(20);
            entity.Property(e =>
            e.ProviderTxnNo).HasMaxLength(50).IsUnicode(false);
            entity.Property(e =>
            e.ResponseCode).HasMaxLength(10).IsUnicode(false);
            entity.Property(e => e.CreatedDate).HasColumnType("datetime");
            entity.Property(e => e.ExpiresAt).HasColumnType("datetime");
            entity.Property(e => e.CompletedDate).HasColumnType("datetime");
            entity.HasOne(d => d.Subscription).WithMany(p =>
            p.PaymentTransactions)
            .HasForeignKey(d => d.SubscriptionId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_PaymentTransaction_Subscription");
        });
        // Bổ sung cho cấu hình Payment có sẵn (không thay thế nó)
        modelBuilder.Entity<Payment>(entity =>
        {
            entity.Property(e =>
            e.SubscriptionId).HasColumnName("SubscriptionID");
            entity.HasOne(d => d.Subscription).WithMany(p => p.Payments)
            .HasForeignKey(d => d.SubscriptionId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_Payment_Subscription");
        });
    }
}