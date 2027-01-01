using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RestauranteApp.Domain.Entities;

namespace RestauranteApp.Persistence.Configurations;

internal sealed class CashShiftConfiguration : IEntityTypeConfiguration<CashShift>
{
    public void Configure(EntityTypeBuilder<CashShift> b)
    {
        b.ToTable("cash_shifts");
        b.HasAppId();
        b.HasRowVersion();
        b.Property(s => s.OpeningCash).HasPrecision(14, 2);
        b.Property(s => s.ExpectedCash).HasPrecision(14, 2);
        b.Property(s => s.CountedCash).HasPrecision(14, 2);
        b.Property(s => s.DifferenceReason).HasMaxLength(200);
        b.HasOne(s => s.OpenedBy).WithMany().HasForeignKey(s => s.OpenedById).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(s => s.ClosedBy).WithMany().HasForeignKey(s => s.ClosedById).OnDelete(DeleteBehavior.Restrict);
        // Un solo turno abierto por restaurante, aunque dos personas lo abran al mismo tiempo.
        b.HasIndex(s => s.TenantId).IsUnique().HasFilter("closed_at IS NULL").HasDatabaseName("ux_cash_shifts_open");
        b.HasIndex(s => new { s.TenantId, s.OpenedAt });
    }
}

internal sealed class CashMovementConfiguration : IEntityTypeConfiguration<CashMovement>
{
    public void Configure(EntityTypeBuilder<CashMovement> b)
    {
        b.ToTable("cash_movements");
        b.HasAppId();
        b.Property(m => m.Amount).HasPrecision(14, 2);
        b.Property(m => m.Reason).HasMaxLength(200);
        b.HasOne<CashShift>().WithMany().HasForeignKey(m => m.ShiftId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(m => m.User).WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(m => new { m.TenantId, m.ShiftId });
    }
}

internal sealed class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    public void Configure(EntityTypeBuilder<Payment> b)
    {
        b.ToTable("payments");
        b.HasAppId();
        b.HasRowVersion();
        b.Property(p => p.Amount).HasPrecision(12, 2);
        b.Property(p => p.Tip).HasPrecision(12, 2);
        b.Property(p => p.Received).HasPrecision(12, 2);
        b.Property(p => p.RefundedAmount).HasPrecision(12, 2);
        b.Property(p => p.Reference).HasMaxLength(60);
        b.Property(p => p.Method).HasConversion<string>().HasMaxLength(20);
        b.HasOne(p => p.Order).WithMany(o => o.Payments).HasForeignKey(p => p.OrderId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CashShift>().WithMany().HasForeignKey(p => p.ShiftId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(p => p.User).WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(p => p.Refunds).WithOne().HasForeignKey(r => r.PaymentId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(p => new { p.TenantId, p.OrderId });
        b.HasIndex(p => new { p.TenantId, p.ShiftId });
        b.HasIndex(p => new { p.TenantId, p.CreatedAt });
    }
}

internal sealed class RefundConfiguration : IEntityTypeConfiguration<Refund>
{
    public void Configure(EntityTypeBuilder<Refund> b)
    {
        b.ToTable("refunds");
        b.HasAppId();
        b.Property(r => r.Amount).HasPrecision(12, 2);
        b.Property(r => r.Reason).HasMaxLength(200);
        b.Property(r => r.Method).HasConversion<string>().HasMaxLength(20);
        b.HasOne<CashShift>().WithMany().HasForeignKey(r => r.ShiftId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(r => new { r.TenantId, r.ShiftId });
        b.HasIndex(r => new { r.TenantId, r.CreatedAt });
    }
}

internal sealed class SequenceConfiguration : IEntityTypeConfiguration<Sequence>
{
    public void Configure(EntityTypeBuilder<Sequence> b)
    {
        b.ToTable("sequences");
        b.HasKey(s => new { s.TenantId, s.Name });
        b.Property(s => s.Name).HasMaxLength(20);
    }
}
