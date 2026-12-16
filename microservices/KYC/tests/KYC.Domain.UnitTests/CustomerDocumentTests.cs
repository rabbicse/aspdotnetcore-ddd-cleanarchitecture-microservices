using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.Enums;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;

namespace KYC.Domain.UnitTests;

public class CustomerDocumentTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 28, 12, 0, 0, TimeSpan.Zero);

    private readonly FixedTimeProvider _clock = new(Now);

    private Customer Registered()
    {
        var customer = Customer.Register(
            PersonName.Create("Ada", "Lovelace"), DateOfBirth.Create(new DateOnly(1990, 5, 17), _clock), null, _clock);
        customer.ClearDomainEvents();
        return customer;
    }

    [Fact]
    public void Requesting_an_upload_records_a_pending_document_and_raises_an_event()
    {
        var customer = Registered();

        var document = customer.RequestDocumentUpload(DocumentKind.IdentityDocument, " Image/JPEG ", 2048, _clock);

        Assert.Same(document, Assert.Single(customer.Documents));
        Assert.Equal(DocumentStatus.Pending, document.Status);
        Assert.Equal("image/jpeg", document.ContentType);
        Assert.Equal(2048, document.Size);
        Assert.Equal(Now.UtcDateTime, document.RequestedAt);
        Assert.Null(document.UploadedAt);
        var raised = Assert.IsType<CustomerDocumentUploadRequestedDomainEvent>(Assert.Single(customer.DomainEvents));
        Assert.Equal(customer.Id, raised.AggregateId);
        Assert.Equal(document.Id, raised.DocumentId);
    }

    [Fact]
    public void Requesting_an_upload_does_not_change_the_verification_status()
    {
        var customer = Registered();
        customer.Verify(_clock);

        customer.RequestDocumentUpload(DocumentKind.Selfie, "image/png", 1, _clock);

        Assert.Equal(KYCStatus.Verified, customer.Status);
    }

    [Theory]
    [InlineData("image/gif", 100)]
    [InlineData("text/html", 100)]
    [InlineData("", 100)]
    [InlineData("application/pdf", 0)]
    [InlineData("application/pdf", -1)]
    [InlineData("application/pdf", Customer.MaxDocumentSize + 1)]
    public void A_disallowed_type_or_size_is_refused(string contentType, long size)
    {
        var customer = Registered();

        Assert.Throws<DomainException>(() => customer.RequestDocumentUpload(DocumentKind.Selfie, contentType, size, _clock));
        Assert.Empty(customer.Documents);
        Assert.Empty(customer.DomainEvents);
    }

    [Fact]
    public void An_unknown_kind_is_refused()
    {
        var customer = Registered();

        Assert.Throws<DomainException>(() => customer.RequestDocumentUpload((DocumentKind)42, "image/png", 1, _clock));
    }

    [Fact]
    public void A_customer_has_at_most_the_maximum_number_of_documents()
    {
        var customer = Registered();
        for (var i = 0; i < Customer.MaxDocuments; i++)
        {
            customer.RequestDocumentUpload(DocumentKind.Selfie, "image/png", 1, _clock);
        }

        Assert.Throws<DomainException>(() => customer.RequestDocumentUpload(DocumentKind.Selfie, "image/png", 1, _clock));
        Assert.Equal(Customer.MaxDocuments, customer.Documents.Count);
    }

    [Fact]
    public void A_deleted_customer_accepts_no_documents()
    {
        var customer = Registered();
        var document = customer.RequestDocumentUpload(DocumentKind.Selfie, "image/png", 1, _clock);
        customer.Delete(_clock);

        Assert.Throws<DomainException>(() => customer.RequestDocumentUpload(DocumentKind.Selfie, "image/png", 1, _clock));
        Assert.Throws<DomainException>(() => customer.CompleteDocumentUpload(document.Id, 1, "image/png", _clock));
    }

    [Fact]
    public void Completing_a_matching_upload_marks_it_uploaded_and_raises_an_event()
    {
        var customer = Registered();
        var document = customer.RequestDocumentUpload(DocumentKind.ProofOfAddress, "application/pdf", 500, _clock);
        customer.ClearDomainEvents();
        var later = new FixedTimeProvider(Now.AddMinutes(2));

        customer.CompleteDocumentUpload(document.Id, 500, "Application/PDF", later);

        Assert.Equal(DocumentStatus.Uploaded, document.Status);
        Assert.Equal(Now.UtcDateTime.AddMinutes(2), document.UploadedAt);
        var raised = Assert.IsType<CustomerDocumentUploadedDomainEvent>(Assert.Single(customer.DomainEvents));
        Assert.Equal(document.Id, raised.DocumentId);
        Assert.Equal(DocumentKind.ProofOfAddress, raised.Kind);
    }

    [Fact]
    public void Completing_twice_changes_nothing_the_second_time()
    {
        var customer = Registered();
        var document = customer.RequestDocumentUpload(DocumentKind.Selfie, "image/png", 1, _clock);
        customer.CompleteDocumentUpload(document.Id, 1, "image/png", _clock);
        customer.ClearDomainEvents();

        customer.CompleteDocumentUpload(document.Id, 1, "image/png", _clock);

        Assert.Empty(customer.DomainEvents);
    }

    [Theory]
    [InlineData(2, "image/png")]
    [InlineData(1, "image/jpeg")]
    [InlineData(1, null)]
    public void A_stored_file_that_differs_from_the_declaration_is_refused(long storedSize, string? storedType)
    {
        var customer = Registered();
        var document = customer.RequestDocumentUpload(DocumentKind.Selfie, "image/png", 1, _clock);
        customer.ClearDomainEvents();

        Assert.Throws<DomainException>(() => customer.CompleteDocumentUpload(document.Id, storedSize, storedType, _clock));
        Assert.Equal(DocumentStatus.Pending, document.Status);
        Assert.Empty(customer.DomainEvents);
    }

    [Fact]
    public void Completing_an_unknown_document_is_refused()
    {
        var customer = Registered();

        Assert.Throws<DomainException>(() => customer.CompleteDocumentUpload(Guid.NewGuid(), 1, "image/png", _clock));
    }
}
