using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Unbreakable.Data;
using Unbreakable.Models;

namespace Unbreakable.Auth;

internal sealed class MessageAuthorizationSync(UnbreakableContext db, OpenFgaClient fga, OpenFgaSettings settings,
    ILogger<MessageAuthorizationSync> logger)
{
    public async Task<bool> TryFinishAsync(int id, AuthorizationState operation, CancellationToken cancellationToken)
    {
        try
        {
            await ProcessNextAsync(cancellationToken, id);
            return operation == AuthorizationState.PendingCreate
                ? await db.Messages.AnyAsync(m => m.Id == id && m.AuthorizationState == AuthorizationState.Ready, cancellationToken)
                : !await db.Messages.AnyAsync(m => m.Id == id, cancellationToken);
        }
        catch (DbException)
        {
            logger.LogWarning("The durable authorization change for message {MessageId} will be retried.", id);
            return false;
        }
    }

    public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken, int? id = null)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // The worker and request path share this lock and the same retryable operation.
        var changes = await db.Messages.FromSql($"""
            SELECT * FROM "Messages"
            WHERE "Id" = COALESCE({id}, "Id")
              AND "IdentityIssuer" = {settings.Issuer}
              AND "AuthorizationState" IN ({(int)AuthorizationState.PendingCreate}, {(int)AuthorizationState.PendingDelete})
              AND ("AuthorizationRetryAt" IS NULL OR "AuthorizationRetryAt" <= now())
            ORDER BY "Id"
            LIMIT 1
            FOR UPDATE
            """).AsNoTracking().ToListAsync(cancellationToken);
        var message = changes.SingleOrDefault();
        if (message == null)
            return false;

        var row = db.Messages.Where(m => m.Id == message.Id);
        try
        {
            // Hold the row lock until the bounded write finishes, even if the caller disconnects.
            await fga.WriteRelationshipsAsync(message);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        {
            var retryAt = DateTime.UtcNow.AddSeconds(10);
            await row.ExecuteUpdateAsync(change => change.SetProperty(m => m.AuthorizationRetryAt, retryAt), cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            logger.LogWarning("OpenFGA could not confirm the relationship change for message {MessageId}.", message.Id);
            return true;
        }

        if (message.AuthorizationState == AuthorizationState.PendingCreate)
        {
            await row.ExecuteUpdateAsync(change => change
                .SetProperty(m => m.AuthorizationState, AuthorizationState.Ready)
                .SetProperty(m => m.AuthorizationRetryAt, (DateTime?)null), cancellationToken);
        }
        else
        {
            await row.ExecuteDeleteAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}

internal sealed class MessageAuthorizationWorker(IServiceScopeFactory scopeFactory, ILogger<MessageAuthorizationWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var sync = scope.ServiceProvider.GetRequiredService<MessageAuthorizationSync>();
                if (await sync.ProcessNextAsync(stoppingToken))
                    continue;
            }
            catch (Exception error) when ((error is DbException or TimeoutException) && !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Authorization synchronization could not reach the application database.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), stoppingToken);
        }
    }
}
