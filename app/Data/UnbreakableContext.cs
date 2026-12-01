using Microsoft.EntityFrameworkCore;
using Unbreakable.Models;

namespace Unbreakable.Data;

public class UnbreakableContext : DbContext
{
    public UnbreakableContext(DbContextOptions<UnbreakableContext> options)
        : base(options)
    {
    }

    public DbSet<Message> Messages { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Message>().Property(message => message.AuthorizationState)
            .HasDefaultValue(AuthorizationState.Unmapped);
        modelBuilder.Entity<Message>().Property(message => message.AuthorizationRetryAt);
    }
}
