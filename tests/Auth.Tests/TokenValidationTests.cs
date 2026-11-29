using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Tokens;
using Unbreakable.Auth;
using Xunit;

namespace Auth.Tests;

public class TokenValidationTests
{
    const string Issuer = "https://identity.example.test/auth/realms/unbreakable";
    const string Audience = "unbreakable-api";

    [Theory]
    [InlineData("valid", HttpStatusCode.OK)]
    [InlineData("missing", HttpStatusCode.Unauthorized)]
    [InlineData("malformed", HttpStatusCode.Unauthorized)]
    [InlineData("signature", HttpStatusCode.Unauthorized)]
    [InlineData("issuer", HttpStatusCode.Unauthorized)]
    [InlineData("audience", HttpStatusCode.Unauthorized)]
    [InlineData("expired", HttpStatusCode.Unauthorized)]
    [InlineData("future", HttpStatusCode.Unauthorized)]
    [InlineData("no-sub", HttpStatusCode.Unauthorized)]
    [InlineData("id-token", HttpStatusCode.Unauthorized)]
    [InlineData("hs256", HttpStatusCode.Unauthorized)]
    [InlineData("rs512", HttpStatusCode.Unauthorized)]
    [InlineData("unsigned", HttpStatusCode.Unauthorized)]
    [InlineData("no-exp", HttpStatusCode.Unauthorized)]
    public async Task MiddlewareEnforcesAccessTokenValidation(string scenario, HttpStatusCode expected)
    {
        using var rsa = RSA.Create(2048);
        using var otherRsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-signing-key" };
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders(); // Test output must never contain raw tokens.
        builder.Configuration["Oidc:Issuer"] = Issuer;
        builder.Configuration["Oidc:Audience"] = Audience;
        builder.WebHost.UseTestServer();
        builder.AddOidcAuthentication();
        builder.Services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
        {
            options.Configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
            options.Configuration.SigningKeys.Add(key);
            options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(options.Configuration);
        });
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/api/me", (ClaimsPrincipal user) => user.FindFirst("sub")!.Value).RequireAuthorization();
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-User", "forged-user");
        if (scenario != "missing")
        {
            var now = DateTime.UtcNow;
            var claims = new List<Claim> { new("typ", scenario == "id-token" ? "ID" : "Bearer") };
            if (scenario != "no-sub") claims.Add(new Claim("sub", "stable-subject"));
            SecurityKey signingKey = scenario == "signature" ? new RsaSecurityKey(otherRsa) { KeyId = key.KeyId } : key;
            var algorithm = scenario == "rs512" ? SecurityAlgorithms.RsaSha512 : SecurityAlgorithms.RsaSha256;
            if (scenario == "hs256")
            {
                algorithm = SecurityAlgorithms.HmacSha256;
                signingKey = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(64));
            }
            var jwt = new JwtSecurityToken(
                issuer: scenario == "issuer" ? Issuer + "-other" : Issuer,
                audience: scenario == "audience" ? "other-api" : Audience,
                claims: claims,
                notBefore: scenario == "future" ? now.AddMinutes(5) : now.AddMinutes(-10),
                expires: scenario == "no-exp" ? null : scenario == "expired" ? now.AddMinutes(-5) : now.AddMinutes(10),
                signingCredentials: scenario == "unsigned" ? null : new SigningCredentials(signingKey, algorithm));
            var token = scenario == "malformed" ? "not.a.jwt" : new JwtSecurityTokenHandler().WriteToken(jwt);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        using var response = await client.GetAsync("/api/me");
        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.OK) Assert.Equal("stable-subject", await response.Content.ReadAsStringAsync());
    }
}
