using System.Threading.RateLimiting;
using BuddyChat.Api.Models;
using BuddyChat.Authentication;
using BuddyChat.Chatbot;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace BuddyChat.Api;

public static class ApiConfiguration
{
    public static IServiceCollection AddApi(
        this IServiceCollection services,
        IConfiguration configuration,
        IWebHostEnvironment environment)
    {
        var usersFile = configuration["Authentication:UsersFile"] ?? "users.json";
        var usersFilePath = Path.GetFullPath(usersFile, environment.ContentRootPath);
        services.AddSingleton<IUserCredentialService>(UserCredentialService.Load(usersFilePath));

        services
            .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.Cookie.Name = "BuddyChat.Session";
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.ExpireTimeSpan = TimeSpan.FromHours(8);
                options.SlidingExpiration = true;
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
            });
        services.AddAuthorization();
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy("login", context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 10,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));
        });

        var configuredResponseMode = configuration["Chatbot:ResponseMode"]?.Trim();
        var responseMode = string.IsNullOrEmpty(configuredResponseMode)
            || configuredResponseMode.Equals("Stream", StringComparison.OrdinalIgnoreCase)
                ? "stream"
                : configuredResponseMode.Equals("Once", StringComparison.OrdinalIgnoreCase)
                    ? "once"
                    : throw new InvalidOperationException("Chatbot:ResponseMode must be set to 'Stream' or 'Once'.");

        var maxMessageLength = configuration.GetValue<int?>("Chatbot:MaxMessageLength") ?? 500;
        if (maxMessageLength < 1)
        {
            throw new InvalidOperationException("Chatbot:MaxMessageLength must be a positive integer.");
        }

        services.AddSingleton(new ChatbotApiOptions(
            configuration["Chatbot:Name"] ?? "Chatbot",
            responseMode,
            maxMessageLength,
            configuration.GetValue("Chatbot:SpeechRecognitionEnabled", false)));

        return services;
    }

    public static WebApplication UseApi(this WebApplication app)
    {
        app.UseRouting();
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        return app;
    }

    public static WebApplication MapApi(this WebApplication app)
    {
        app.MapAuthEndpoints();
        app.MapChatEndpoints();
        return app;
    }
}
