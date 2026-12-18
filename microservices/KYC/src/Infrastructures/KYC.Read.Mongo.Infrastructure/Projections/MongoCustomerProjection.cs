using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Projections;
using Mehedi.Application.SharedKernel.Persistence;

namespace KYC.Read.Mongo.Infrastructure.Projections;

/// <summary>Keeps the MongoDB read model (<see cref="CustomerQueryModel"/>) equal to the write model's current state.</summary>
/// <remarks>An upsert or delete keyed by customer id: replaying an event, or seeing events out of order, is harmless.</remarks>
public sealed class MongoCustomerProjection(IReadDbContext readDb) : ICustomerProjection
{
    public Task ProjectAsync(CustomerProjectionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        var id = context.CustomerId;
        if (context.IsGone)
        {
            return readDb.DeleteAsync<CustomerQueryModel>(model => model.Id == id);
        }

        var model = ToQueryModel(context.Customer!);
        return readDb.UpsertAsync(model, filter => filter.Id == id);
    }

    /// <summary>The read model of <paramref name="customer"/>.</summary>
    public static CustomerQueryModel ToQueryModel(CustomerSnapshot customer)
    {
        ArgumentNullException.ThrowIfNull(customer);

        // A date of birth has no time zone; store midnight UTC so no client or driver shifts the day.
        var model = new CustomerQueryModel(
            customer.Id,
            customer.FirstName,
            customer.LastName,
            customer.DateOfBirth.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
            customer.Status)
        {
            OwnerId = customer.OwnerId,
            PendingSince = customer.Status == CustomerQueryModel.Pending ? customer.DetailsChangedAt : null,
            Documents = customer.Documents
                .Select(d => new CustomerDocumentQueryModel(d.DocumentId, d.Kind, d.ContentType, d.Size, d.UploadedAt))
                .ToList(),
        };

        return customer.RejectionReason is null ? model : model.WithStatus(customer.Status, customer.RejectionReason);
    }
}
