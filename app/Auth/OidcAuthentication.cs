using System.Net.Sockets;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace Unbreakable.Auth;

public static class OidcAuthentication
{
    public static void AddOidcAuthentication(this WebApplicationBuilder builder)
    {
        var issuer = builder.Configuration["Oidc:Issuer"]
            ?? throw new InvalidOperationException("Oidc:Issuer must be configured.");
        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var issuerUri) || issuerUri.Scheme != "https")
            throw new InvalidOperationException("Oidc:Issuer must be an absolute HTTPS URL.");
        var audience = builder.Configuration["Oidc:Audience"]
            ?? throw new InvalidOperationException("Oidc:Audience must be configured.");
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.Authority = issuer;
            options.Audience = audience;
            options.RequireHttpsMetadata = true;
            options.MapInboundClaims = false;
            options.IncludeErrorDetails = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                RequireSignedTokens = true,
                ValidateIssuer = true,
                ValidIssuer = issuer,
                ValidateAudience = true,
                ValidAudience = audience,
                ValidateLifetime = true,
                RequireExpirationTime = true,
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                ValidTypes = ["JWT", "at+jwt"],
                ClockSkew = TimeSpan.FromSeconds(15),
                NameClaimType = "preferred_username"
            };
            options.Events = new JwtBearerEvents
            {
                OnTokenValidated = context =>
                {
                    // Keycloak ID tokens have typ=ID. Only accept access tokens.
                    var subject = context.Principal?.FindFirst("sub")?.Value;
                    if (string.IsNullOrWhiteSpace(subject) || subject.Length > 255
                        || context.Principal?.FindFirst("typ")?.Value != "Bearer")
                        context.Fail("An access token with a subject is required.");
                    return Task.CompletedTask;
                }
            };
            var proxyHost = builder.Configuration["Oidc:ProxyHost"];
            if (!string.IsNullOrWhiteSpace(proxyHost))
            {
                var proxyPort = builder.Configuration.GetValue("Oidc:ProxyPort", 8443);
                // Connect to the internal proxy while retaining the public HTTPS
                // URL, SNI and full certificate verification (also for localhost).
                options.BackchannelHttpHandler = new SocketsHttpHandler
                {
                    UseProxy = false,
                    ConnectCallback = async (context, cancellationToken) =>
                    {
                        if (context.DnsEndPoint.Host != issuerUri.Host || context.DnsEndPoint.Port != issuerUri.Port)
                            throw new HttpRequestException("Unexpected OIDC backchannel destination.");
                        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                        try
                        {
                            await socket.ConnectAsync(proxyHost, proxyPort, cancellationToken);
                            return new NetworkStream(socket, ownsSocket: true);
                        }
                        catch { socket.Dispose(); throw; }
                    }
                };
            }
        });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IdentityDirectory>();
    }
}
