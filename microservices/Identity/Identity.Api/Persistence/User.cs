using Microsoft.AspNetCore.Identity;

namespace Identity.Api.Persistence;

public class User: IdentityUser
{
    public string? Initials { get; set; }
}
