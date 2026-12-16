using FluentValidation;

namespace KYC.Application.UseCases.Customers.Queries;

public sealed class GetAllCustomerQueryValidator : AbstractValidator<GetAllCustomerQuery>
{
    public GetAllCustomerQueryValidator()
    {
        RuleFor(query => query.Page)
            .InclusiveBetween(1, GetAllCustomerQuery.MaxPage);

        RuleFor(query => query.PageSize)
            .InclusiveBetween(1, GetAllCustomerQuery.MaxPageSize);
    }
}
