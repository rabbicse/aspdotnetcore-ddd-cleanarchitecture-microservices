using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KYC.Write.MsSql.Infrastructure.EfConfigurations;

/// <summary>
/// Maps the <see cref="Customer"/> aggregate onto the <c>Customer</c> table. Value objects are stored in the
/// customer's row: <see cref="PersonName"/> and <see cref="DateOfBirth"/> as complex properties, <see cref="Address"/>
/// as an owned type. Column names stay those of the original schema.
/// </summary>
public class CustomerConfiguration : IEntityTypeConfiguration<Customer>
{
    public const int StatusMaxLength = 20;

    public void Configure(EntityTypeBuilder<Customer> builder)
    {
        builder.ToTable(nameof(Customer));

        builder.HasKey(customer => customer.Id);

        // The domain generates ids (Customer.Register); the database never does.
        builder.Property(customer => customer.Id).ValueGeneratedNever();

        builder.ComplexProperty(customer => customer.Name, name =>
        {
            name.Property(n => n.FirstName).HasColumnName("FirstName").HasMaxLength(PersonName.MaxLength).IsRequired();
            name.Property(n => n.LastName).HasColumnName("LastName").HasMaxLength(PersonName.MaxLength).IsRequired();
        });

        builder.ComplexProperty(customer => customer.DateOfBirth, dateOfBirth =>
            dateOfBirth.Property(d => d.Value).HasColumnName("Dob").HasColumnType("date"));

        builder.OwnsOne(customer => customer.Address);

        builder.Property(customer => customer.Status)
            .HasConversion<string>()
            .HasMaxLength(StatusMaxLength);

        builder.Property(customer => customer.RejectionReason).HasMaxLength(Customer.MaxRejectionReasonLength);

        // Soft delete: deleted customers stay in the table but are invisible to every query.
        builder.HasQueryFilter(customer => !customer.IsDeleted);

        builder.Ignore(customer => customer.DomainEvents);
    }
}
