namespace KYC.Analytics.ClickHouse.Infrastructure.Feed;

/// <summary>
/// Turns a date of birth into a coarse age band. Analytics stores only the band, never the date of birth, so the
/// fact table holds no personal data.
/// </summary>
public static class AgeBand
{
    public const string Under18 = "0-17";

    /// <summary>The bands, youngest first. <c>65+</c> is open-ended.</summary>
    public static readonly IReadOnlyList<string> All = [Under18, "18-24", "25-34", "35-44", "45-54", "55-64", "65+"];

    /// <summary>The band of someone born on <paramref name="dateOfBirth"/>, on <paramref name="onDate"/>.</summary>
    public static string Of(DateOnly dateOfBirth, DateOnly onDate) => AgeOn(dateOfBirth, onDate) switch
    {
        < 18 => Under18,
        < 25 => "18-24",
        < 35 => "25-34",
        < 45 => "35-44",
        < 55 => "45-54",
        < 65 => "55-64",
        _ => "65+",
    };

    /// <summary>Age in whole years (a birthday on 29 February counts on 28 February in other years, as in <c>DateOfBirth.AgeOn</c>).</summary>
    public static int AgeOn(DateOnly dateOfBirth, DateOnly onDate)
    {
        var age = onDate.Year - dateOfBirth.Year;
        return dateOfBirth.AddYears(age) > onDate ? age - 1 : age;
    }
}
