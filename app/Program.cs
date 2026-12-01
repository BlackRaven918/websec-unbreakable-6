using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using System.Text.RegularExpressions;
using Unbreakable.Data;
using Unbreakable.Models;
using Unbreakable.Auth;

var builder = WebApplication.CreateBuilder(args);
builder.AddOidcAuthentication();
var fgaSettings = OpenFgaSettings.Load(builder.Configuration);
builder.Services.AddSingleton(fgaSettings);
builder.Services.AddHttpClient<OpenFgaClient>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["OpenFga:Url"] ?? "http://openfga:8080");
    client.Timeout = TimeSpan.FromSeconds(5);
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
builder.Services.AddScoped<MessageAuthorizationSync>();
builder.Services.AddHostedService<MessageAuthorizationWorker>();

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
                ALTER TABLE "Messages" ADD COLUMN IF NOT EXISTS "AuthorizationState" integer NOT NULL DEFAULT 0;
                ALTER TABLE "Messages" ADD COLUMN IF NOT EXISTS "AuthorizationRetryAt" timestamptz NULL;
                ALTER TABLE "Messages" ALTER COLUMN "Sender" TYPE varchar(255);
                ALTER TABLE "Messages" ALTER COLUMN "Recipient" TYPE varchar(255);
                """);
            // Queue identities that were explicitly mapped before OpenFGA was installed.
            context.Database.ExecuteSqlInterpolated($"""
                UPDATE "Messages"
                SET "AuthorizationState" = {(int)AuthorizationState.PendingCreate}
                WHERE "AuthorizationState" = {(int)AuthorizationState.Unmapped}
                  AND "IdentityIssuer" = {fgaSettings.Issuer}
                  AND "SenderSub" <> '' AND "RecipientSub" <> ''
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

// All API routes require a valid access token.
var api = app.MapGroup("/api").RequireAuthorization();
api.MapGet("/me", (ClaimsPrincipal user) => Results.Ok(new
{
    sub = user.FindFirst("sub")!.Value,
    name = user.FindFirst("preferred_username")?.Value ?? user.FindFirst("sub")!.Value,
    issuer = user.FindFirst("iss")!.Value
}));

api.MapGet("/users", async (IdentityDirectory directory, CancellationToken cancellationToken) =>
    Results.Ok(await directory.ReadAsync(cancellationToken)));

api.MapGet("/messages", async (HttpRequest request, ClaimsPrincipal user, UnbreakableContext db,
    OpenFgaClient fga, CancellationToken cancellationToken) =>
{
    var readable = await ReadableMessages(user, db, fga, cancellationToken);
    var from = request.Query["from"].ToString();
    var query = request.Query["q"].ToString();
    var messages = readable
        .Where(m => (from.Length == 0 || m.Sender == from)
            && (query.Length == 0 || m.Sender.Contains(query, StringComparison.OrdinalIgnoreCase)))
        .OrderByDescending(m => m.SentAt);
    return Results.Ok(messages);
});

api.MapGet("/messages/export", async (ClaimsPrincipal user, UnbreakableContext db, OpenFgaClient fga,
    CancellationToken cancellationToken) =>
{
    var readable = await ReadableMessages(user, db, fga, cancellationToken);
    return Results.Text(JsonConvert.SerializeObject(readable.OrderBy(m => m.SentAt), Formatting.Indented), "application/json");
});

api.MapGet("/messages/{id:int}", async (int id, ClaimsPrincipal user, UnbreakableContext db, OpenFgaClient fga,
    CancellationToken cancellationToken) =>
{
    if (!await fga.CheckAsync(Subject(user), "can_read", id, cancellationToken))
    {
        return Results.NotFound();
    }

    var message = await ReadyMessages(db, user).SingleOrDefaultAsync(m => m.Id == id, cancellationToken);
    return message == null ? Results.NotFound() : Results.Ok(message);
});

api.MapPost("/messages", async (SendMessage message, ClaimsPrincipal user, UnbreakableContext db,
    IdentityDirectory directory, MessageAuthorizationSync sync, CancellationToken cancellationToken) =>
{
    var users = await directory.ReadAsync(cancellationToken);
    var recipient = users.SingleOrDefault(u => u.Sub == message.Recipient);
    var senderName = user.FindFirst("preferred_username")?.Value ?? Subject(user);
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
        SenderSub = Subject(user), RecipientSub = recipient.Sub,
        IdentityIssuer = user.FindFirst("iss")!.Value,
        AuthorizationState = AuthorizationState.PendingCreate,
        Subject = message.Subject, Body = message.Body, SentAt = DateTime.UtcNow
    };
    db.Messages.Add(stored);
    await db.SaveChangesAsync(cancellationToken);

    return await sync.TryFinishAsync(stored.Id, AuthorizationState.PendingCreate, cancellationToken)
        ? Results.Created($"/api/messages/{stored.Id}",
            new { stored.Id, stored.SenderSub, stored.Sender, stored.RecipientSub, stored.Recipient })
        : Results.Accepted(value: new { id = stored.Id, status = "pending" });
});

api.MapDelete("/messages/{id:int}", async (int id, ClaimsPrincipal user, UnbreakableContext db, OpenFgaClient fga,
    MessageAuthorizationSync sync, CancellationToken cancellationToken) =>
{
    if (!await fga.CheckAsync(Subject(user), "can_delete", id, cancellationToken))
    {
        return Results.NotFound();
    }

    var updated = await ReadyMessages(db, user).Where(m => m.Id == id)
        .ExecuteUpdateAsync(change => change
            .SetProperty(m => m.AuthorizationState, AuthorizationState.PendingDelete), cancellationToken);
    if (updated == 0)
        return Results.NotFound();

    return await sync.TryFinishAsync(id, AuthorizationState.PendingDelete, cancellationToken)
        ? Results.NoContent()
        : Results.Accepted(value: new { status = "pending" });
});

app.Run();

static string Subject(ClaimsPrincipal user) => user.FindFirst("sub")!.Value;

static IQueryable<Message> ReadyMessages(UnbreakableContext db, ClaimsPrincipal user)
{
    var issuer = user.FindFirst("iss")!.Value;
    return db.Messages.AsNoTracking().Where(m => m.IdentityIssuer == issuer
        && m.AuthorizationState == AuthorizationState.Ready);
}

static async Task<List<Message>> ReadableMessages(ClaimsPrincipal user, UnbreakableContext db, OpenFgaClient fga,
    CancellationToken cancellationToken)
{
    var ready = ReadyMessages(db, user);
    var ids = await ready.Select(m => m.Id).ToArrayAsync(cancellationToken);
    var allowed = await fga.ReadableMessagesAsync(Subject(user), ids, cancellationToken);
    return await ready.Where(m => allowed.Contains(m.Id)).ToListAsync(cancellationToken);
}

// Ignore an optional legacy Sender field; identity always comes from the token.
// Unknown fields (including key material) are rejected.
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public record SendMessage(string Recipient, string Subject, string Body, string Sender = null);
