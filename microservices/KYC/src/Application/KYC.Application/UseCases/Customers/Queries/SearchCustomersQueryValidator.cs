using FluentValidation;
using KYC.Domain.Enums;

namespace KYC.Application.UseCases.Customers.Queries;

public sealed class SearchCustomersQueryValidator : AbstractValidator<SearchCustomersQuery>
{
    public SearchCustomersQueryValidator()
    {
        RuleFor(query => query.Query)
            .NotEmpty()
            .MaximumLength(SearchCustomersQuery.MaxQueryLength);

        RuleFor(query => query.Status)
            .Must(status => SearchCustomersQuery.NormaliseStatus(status) is not null)
            .When(query => !string.IsNullOrWhiteSpace(query.Status))
            .WithMessage($"Status must be one of: {string.Join(", ", Enum.GetNames<KYCStatus>())}.");

        RuleFor(query => query.Page)
            .GreaterThanOrEqualTo(1);

        RuleFor(query => query.PageSize)
            .InclusiveBetween(1, SearchCustomersQuery.MaxPageSize);

        RuleFor(query => query)
            .Must(query => (long)query.Page * query.PageSize <= SearchCustomersQuery.MaxResultWindow)
            .When(query => query.Page >= 1 && query.PageSize >= 1)
            .OverridePropertyName(nameof(SearchCustomersQuery.Page))
            .WithMessage($"Page * pageSize cannot exceed {SearchCustomersQuery.MaxResultWindow}; narrow the search instead.");
    }
}
