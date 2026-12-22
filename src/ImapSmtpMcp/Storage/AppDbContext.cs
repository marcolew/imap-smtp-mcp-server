using ImapSmtpMcp.Accounts;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace ImapSmtpMcp.Storage;

/// <summary>
/// This host's whole state: OpenIddict's four tables (clients, authorizations, scopes, tokens),
/// the DataProtection key ring, and the local account. Mail itself is never stored here; it stays
/// on the IMAP server.
/// </summary>
public sealed class AppDbContext : DbContext, IDataProtectionKeyContext {
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();
    public DbSet<LocalAccount> Accounts => Set<LocalAccount>();

    protected override void OnModelCreating(ModelBuilder builder) {
        base.OnModelCreating(builder);
        builder.UseOpenIddict();

        builder.Entity<LocalAccount>(entity => {
            entity.ToTable("LocalAccount");
            entity.HasKey(a => a.Id);
            entity.Property(a => a.Id).ValueGeneratedNever();
            entity.Property(a => a.UserName).HasMaxLength(100).IsRequired();
            entity.Property(a => a.PasswordHash).IsRequired();
        });
    }
}
