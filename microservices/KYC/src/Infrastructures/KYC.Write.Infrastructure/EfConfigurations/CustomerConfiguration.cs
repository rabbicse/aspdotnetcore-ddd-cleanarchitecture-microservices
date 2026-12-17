using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KYC.Write.Infrastructure.EfConfigurations;

/// <summary>
/// Maps the <see cref="Customer"/> aggregate onto the <c>Customer</c> table. Value objects are stored in the
/// customer's row: <see cref="PersonName"/> and <see cref="DateOfBirth"/> as complex properties, <see cref="Address"/>
/// as an owned type. Column names stay those of the original schema. <see cref="CustomerDocument"/>s go to their own
/// <c>CustomerDocument</c> table.
/// </summary>
public class CustomerConfiguration : IEntityTypeConfiguration<Customer>
{
    public const int StatusMaxLength = 20;
    public const int DocumentKindMaxLength = 30;
    public const int ContentTypeMaxLength = 100;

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

        // The token sub of the user who registered the customer (null without auth). Looked up by GET /api/customers/me
        // and when a user registers again; not unique, because deleted customers keep theirs.
        builder.Property(customer => customer.OwnerId).HasMaxLength(Customer.MaxOwnerIdLength);
        builder.HasIndex(customer => customer.OwnerId);

        // When the current details were submitted; screening results about older details are stale.
        builder.Property(customer => customer.DetailsChangedAt);

        // Soft delete: deleted customers stay in the table but are invisible to every query.
        builder.HasQueryFilter(customer => !customer.IsDeleted);

        // Documents are part of the aggregate: their own table, always loaded with the customer (owned entities need
        // no Include), written through the private list behind Customer.Documents.
        builder.OwnsMany(customer => customer.Documents, document =>
        {
            document.ToTable(nameof(CustomerDocument));
            document.WithOwner().HasForeignKey("CustomerId");
            document.HasKey(d => d.Id);
            document.Property(d => d.Id).ValueGeneratedNever();
            document.Property(d => d.Kind).HasConversion<string>().HasMaxLength(DocumentKindMaxLength);
            document.Property(d => d.ContentType).HasMaxLength(ContentTypeMaxLength).IsRequired();
            document.Property(d => d.Status).HasConversion<string>().HasMaxLength(StatusMaxLength);
            document.HasIndex("CustomerId");
        });
        builder.Navigation(customer => customer.Documents)
            .HasField("_documents")
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Ignore(customer => customer.DomainEvents);
    }
}
