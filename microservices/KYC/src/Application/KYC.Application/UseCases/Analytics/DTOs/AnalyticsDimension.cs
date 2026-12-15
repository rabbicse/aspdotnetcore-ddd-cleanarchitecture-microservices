namespace KYC.Application.UseCases.Analytics.DTOs;

/// <summary>A (non-personal) attribute registrations can be broken down by.</summary>
public enum AnalyticsDimension
{
    /// <summary>The country of the customer's address at registration ("" when none was given).</summary>
    Country,

    /// <summary>The customer's age band at registration, such as <c>25-34</c>.</summary>
    AgeBand,
}
