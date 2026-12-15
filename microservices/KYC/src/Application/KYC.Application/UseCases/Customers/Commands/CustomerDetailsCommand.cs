using System.ComponentModel.DataAnnotations;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Domain.ValueObjects;

namespace KYC.Application.UseCases.Customers.Commands;

/// <summary>The customer details a client sends when registering or updating a customer.</summary>
public abstract class CustomerDetailsCommand
{
    /// <summary>Given name. Required, at most 100 characters.</summary>
    [Required]
    [MaxLength(PersonName.MaxLength)]
    [DataType(DataType.Text)]
    public string FirstName { get; set; } = string.Empty;

    /// <summary>Family name. Required, at most 100 characters.</summary>
    [Required]
    [MaxLength(PersonName.MaxLength)]
    [DataType(DataType.Text)]
    public string LastName { get; set; } = string.Empty;

    /// <summary>Date of birth. Must not be in the future or before 1900-01-01. Any time part is ignored.</summary>
    [Required]
    [DataType(DataType.Date)]
    public DateTime Dob { get; set; }

    /// <summary>Optional postal address.</summary>
    public AddressRequest? CustomerAddress { get; set; }

    internal PersonName ToName() => PersonName.Create(FirstName, LastName);

    internal DateOfBirth ToDateOfBirth(TimeProvider clock) => DateOfBirth.Create(DateOnly.FromDateTime(Dob), clock);

    internal Address ToAddress() => new(
        street: CustomerAddress?.Street,
        city: CustomerAddress?.City,
        state: CustomerAddress?.State,
        country: CustomerAddress?.Country,
        zipcode: CustomerAddress?.ZipCode);
}
