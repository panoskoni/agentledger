using AgentLedger.Samples.RefundAgent.Authorization;
using AgentLedger.Samples.RefundAgent.Constants;
using AgentLedger.Samples.RefundAgent.Models;
using AgentLedger.Samples.RefundAgent.Options;
using AgentLedger.Samples.RefundAgent.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;

namespace AgentLedger.Samples.RefundAgent.Extensions;

/// <summary>
/// Accepts the access tokens of the identity provider and defines who may call which endpoint.
/// </summary>
internal static class AuthenticationExtensions
{
    // The type the demo server writes into the header of its access tokens (RFC 9068).
    private const string AccessTokenType = "at+jwt";

    public static IServiceCollection AddSampleAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(ApiAuthenticationOptions.SectionName).Get<ApiAuthenticationOptions>() ?? new ApiAuthenticationOptions();
        if (options.AllowedClients.Length == 0 || options.AllowedClients.Any(string.IsNullOrWhiteSpace))
        {
            throw new InvalidOperationException($"{ApiAuthenticationOptions.SectionName}:{nameof(options.AllowedClients)} must name the clients whose access tokens the API accepts, with no empty entry.");
        }

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(jwt =>
            {
                jwt.Authority = options.Authority;
                jwt.Audience = options.Audience;
                // The claims keep their names from the token, such as sub and client_id, instead of
                // the long claim type URIs of .NET.
                jwt.MapInboundClaims = false;
                jwt.TokenValidationParameters.NameClaimType = ClaimNames.Name;
                // An identity token is signed with the same key; only an access token opens the API.
                jwt.TokenValidationParameters.ValidTypes = [AccessTokenType];
            });

        services.AddSingleton<RefundApprovers>();
        services.AddSingleton<IAuthorizationHandler, ApproverAuthorizationHandler>();
        services.AddAuthorizationBuilder()
            .AddPolicy(PolicyNames.RefundsApi, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(context => context.User.HasScope(Scopes.Api)
                    && context.User.IsIssuedToAny(options.AllowedClients)
                    && Caller.FromUser(context.User) is not null))
            .AddPolicy(PolicyNames.Approver, policy => policy
                .RequireAuthenticatedUser()
                .AddRequirements(new ApproverRequirement()));

        return services;
    }
}
