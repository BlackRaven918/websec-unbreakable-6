using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using System.Text.RegularExpressions;
using Unbreakable.Data;
using Unbreakable.Models;
using Unbreakable.Auth;

var builder = WebApplication.CreateBuilder(args);
builder.AddOidcAuthentication();

builder.Services.AddDbContext<UnbreakableContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Unbreakable")));

var app = builder.Build();

// Databank aanmaken. Nieuwe berichten worden uitsluitend in de browser versleuteld.
// De databank kan iets later opstarten dan de app, dus we proberen een paar keer.
using (var scope = app.Services.CreateScope())
{
    var context = scope.ServiceProvider.GetRequiredService<UnbreakableContext>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();

    for (var attempt = 1; attempt <= 30; attempt++)
    {
        try
        {
            context.Database.EnsureCreated();
            // Additive migration; do not rewrite legacy names or ciphertext/HMAC.
            using var transaction = context.Database.BeginTransaction();
            context.Database.ExecuteSqlRaw("SELECT pg_advisory_xact_lock(471104)");
            context.Database.ExecuteSqlRaw("""
                ALTER TABLE "Messages" ADD COLUMN IF NOT EXISTS "SenderSub" varchar(255) NULL;
                ALTER TABLE "Messages" ADD COLUMN IF NOT EXISTS "RecipientSub" varchar(255) NULL;
                ALTER TABLE "Messages" ADD COLUMN IF NOT EXISTS "IdentityIssuer" varchar(2048) NULL;
                ALTER TABLE "Messages" ALTER COLUMN "Sender" TYPE varchar(255);
                ALTER TABLE "Messages" ALTER COLUMN "Recipient" TYPE varchar(255);
                """);
            transaction.Commit();
            break;
        }
        catch (Exception ex) when (attempt < 30)
        {
            logger.LogWarning("Databank nog niet bereikbaar ({Error}), poging {Attempt}", ex.Message, attempt);
            Thread.Sleep(2000);
        }
    }
}

app.UseExceptionHandler(error => error.Run(async context =>
{
    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
    await context.Response.WriteAsJsonAsync(new { error = "Dienst tijdelijk niet beschikbaar." });
}));
app.Use(async (context, next) =>
{
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    if (context.Request.Path.StartsWithSegments("/api") || context.Request.Path == "/oidc/config")
        context.Response.Headers.CacheControl = "no-store";
    await next();
});
app.UseAuthentication();
app.UseAuthorization();

// De SPA: index.html, JavaScript en CSS uit wwwroot.
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/health", () => "ok");
app.MapGet("/oidc/config", (IConfiguration configuration) => Results.Ok(new
{
    issuer = configuration["Oidc:Issuer"],
    clientId = configuration["Oidc:ClientId"] ?? "unbreakable-spa"
}));

// Authentication is enforced on every API route. OpenFGA authorization is separate work.
var api = app.MapGroup("/api").RequireAuthorization();
api.MapGet("/me", (System.Security.Claims.ClaimsPrincipal user) => Results.Ok(new
{
    sub = user.FindFirst("sub")!.Value,
    name = user.FindFirst("preferred_username")?.Value ?? user.FindFirst("sub")!.Value,
    issuer = user.FindFirst("iss")!.Value
}));

api.MapGet("/users", async (IdentityDirectory directory, CancellationToken cancellationToken) =>
    Results.Ok(await directory.ReadAsync(cancellationToken)));

api.MapGet("/messages", async (HttpRequest request, UnbreakableContext db) =>
{
    var user = CurrentUser(request);
    if (string.IsNullOrEmpty(user))
    {
        return Results.Unauthorized();
    }

    var issuer = request.HttpContext.User.FindFirst("iss")!.Value;
    var inbox = db.Messages.Where(m => m.IdentityIssuer == issuer && m.SenderSub != null && m.RecipientSub == user);

    var from = request.Query["from"].ToString();
    if (!string.IsNullOrEmpty(from))
    {
        inbox = inbox.Where(m => m.Sender == from);
    }

    return Results.Ok(await inbox.OrderByDescending(m => m.SentAt).ToListAsync());
});

api.MapGet("/messages/export", async (HttpRequest request, UnbreakableContext db) =>
{
    var user = CurrentUser(request);
    if (string.IsNullOrEmpty(user))
    {
        return Results.Unauthorized();
    }

    var messages = await db.Messages
        .Where(m => m.IdentityIssuer == request.HttpContext.User.FindFirst("iss")!.Value
            && m.SenderSub != null && m.RecipientSub == user)
        .OrderBy(m => m.SentAt)
        .ToListAsync();

    return Results.Text(JsonConvert.SerializeObject(messages, Formatting.Indented), "application/json");
});

api.MapGet("/messages/{id:int}", async (int id, HttpRequest request, UnbreakableContext db) =>
{
    var issuer = request.HttpContext.User.FindFirst("iss")!.Value;
    var message = await db.Messages.FirstOrDefaultAsync(m => m.Id == id && m.IdentityIssuer == issuer
        && m.SenderSub != null && m.RecipientSub != null);
    return message == null ? Results.NotFound() : Results.Ok(message);
});

api.MapPost("/messages", async (SendMessage message, HttpRequest request, UnbreakableContext db, IdentityDirectory directory) =>
{
    var user = CurrentUser(request);
    if (string.IsNullOrEmpty(user))
    {
        return Results.Unauthorized();
    }
    var users = await directory.ReadAsync(request.HttpContext.RequestAborted);
    var recipient = users.SingleOrDefault(u => u.Sub == message.Recipient);
    var senderName = request.HttpContext.User.FindFirst("preferred_username")?.Value ?? user;
    if (recipient == null || senderName.Length > 255 || recipient.Name.Length > 255)
    {
        return Results.BadRequest("Kies een geldige ontvanger uit de gebruikerslijst.");
    }
    // Controleer uitsluitend het formaat; de server heeft nooit de sleutel.
    if (message.Subject != "MOD37:1" || message.Body == null || message.Body.Length > 2000
        || !Regex.IsMatch(message.Body, @"\AMOD37:1:[1-9][0-9]{0,3}:[A-Z0-9_]{1,40}:[a-f0-9]{64}\z"))
    {
        return Results.BadRequest("Alleen mod37-berichten met lijnnummer en HMAC-SHA-256 worden opgeslagen.");
    }

    var stored = new Message
    {
        Sender = senderName, Recipient = recipient.Name,
        SenderSub = user, RecipientSub = recipient.Sub,
        IdentityIssuer = request.HttpContext.User.FindFirst("iss")!.Value,
        Subject = message.Subject, Body = message.Body, SentAt = DateTime.UtcNow
    };
    db.Messages.Add(stored);
    await db.SaveChangesAsync();

    return Results.Created($"/api/messages/{stored.Id}", stored);
});

api.MapDelete("/messages/{id:int}", async (int id, HttpRequest request, UnbreakableContext db) =>
{
    var issuer = request.HttpContext.User.FindFirst("iss")!.Value;
    var message = await db.Messages.FirstOrDefaultAsync(m => m.Id == id && m.IdentityIssuer == issuer
        && m.SenderSub != null && m.RecipientSub != null);
    if (message == null)
    {
        return Results.NotFound();
    }

    db.Messages.Remove(message);
    await db.SaveChangesAsync();
    return Results.NoContent();
});

app.Run();

static string CurrentUser(HttpRequest request)
{
    return request.HttpContext.User.FindFirst("sub")?.Value;
}

// Ignore an optional legacy Sender field; identity always comes from the token.
// Unknown fields (including key material) are rejected.
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public record SendMessage(string Recipient, string Subject, string Body, string Sender = null);
