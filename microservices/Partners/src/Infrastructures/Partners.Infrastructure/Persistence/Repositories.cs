using Microsoft.EntityFrameworkCore;
using Partners.Domain.BankPayments;
using Partners.Domain.CardCharges;

namespace Partners.Infrastructure.Persistence;

// The domain's ports on PartnersDbContext. Adds are staged; IUnitOfWork.SaveChangesAsync commits them with the outbox
// rows of the answers they raised (and, in a consumer, the inbox row).

internal sealed class CardChargeRepository(PartnersDbContext dbContext) : ICardChargeRepository
{
    public Task<CardCharge?> GetAsync(Guid topUpId, CancellationToken cancellationToken) =>
        dbContext.CardCharges.FirstOrDefaultAsync(charge => charge.Id == topUpId, cancellationToken);

    public void Add(CardCharge charge) => dbContext.CardCharges.Add(charge);
}

internal sealed class BankPaymentRepository(PartnersDbContext dbContext) : IBankPaymentRepository
{
    public Task<BankPayment?> GetAsync(Guid payoutId, CancellationToken cancellationToken) =>
        dbContext.BankPayments.FirstOrDefaultAsync(payment => payment.Id == payoutId, cancellationToken);

    public void Add(BankPayment payment) => dbContext.BankPayments.Add(payment);
}
