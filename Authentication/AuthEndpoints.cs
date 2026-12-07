using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.RateLimiting;

public static class AuthEndpoints
{
    public static WebApplication MapAuthEndpoints(this WebApplication app)
    {
        app.MapPost("/auth/login", async (
            LoginRequest request,
            IUserCredentialService credentials,
            HttpContext httpContext) =>
        {
            if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrEmpty(request.Password))
            {
                return Results.BadRequest(new { error = "Username and password are required." });
            }

            if (!credentials.Validate(request.Username, request.Password))
            {
                return Results.Unauthorized();
            }

            var identity = new ClaimsIdentity(
                [new Claim(ClaimTypes.Name, request.Username)],
                CookieAuthenticationDefaults.AuthenticationScheme);
            await httpContext.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                new ClaimsPrincipal(identity));

            return Results.NoContent();
        })
        .WithName("Login")
        .WithSummary("Authenticate a user and create a session cookie")
        .RequireRateLimiting("login");

        app.MapGet("/auth/session", (ClaimsPrincipal user) =>
                Results.Ok(new SessionResponse(user.Identity?.Name ?? string.Empty)))
            .RequireAuthorization()
            .WithName("GetSession")
            .WithSummary("Get the current authenticated session");

        app.MapPost("/auth/logout", async (HttpContext httpContext) =>
        {
            await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.NoContent();
        })
        .WithName("Logout")
        .WithSummary("End the current session");

        return app;
    }
}

public sealed record LoginRequest(string Username, string Password);

public sealed record SessionResponse(string Username);
