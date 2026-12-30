using Microsoft.AspNetCore.Identity;

namespace Concerts.Api.Data;

/// <summary>A signed-in user. There's no public sign-up: see UsersEndpoints and the create-user command.</summary>
public class AppUser : IdentityUser;
