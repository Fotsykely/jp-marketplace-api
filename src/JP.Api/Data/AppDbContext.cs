using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using JP.Api.Entities;
using JP.Api.Services;

namespace JP.Api.Data;

// Spring equivalent: the EntityManager and JPA repositories combined.
// IdentityDbContext adds the Identity tables (users, roles...) and the Users DbSet.
public class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<User, IdentityRole<Guid>, Guid>(options), IDataProtectionKeyContext
{
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Shop> Shops => Set<Shop>();
    public DbSet<Item> Items => Set<Item>();
    public DbSet<ItemPhoto> ItemPhotos => Set<ItemPhoto>();
    public DbSet<Favorite> Favorites => Set<Favorite>();
    public DbSet<Offer> Offers => Set<Offer>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<StripeWebhookEvent> StripeWebhookEvents => Set<StripeWebhookEvent>();
    public DbSet<OutboxEmail> OutboxEmails => Set<OutboxEmail>();

    /// <summary>
    /// The keys ASP.NET uses to sign the links of the e-mails (password reset, confirmation). Kept in the database
    /// so they survive a restart and are shared by every instance (see Program.cs).
    /// </summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        // Required: Identity configures its own tables in the base method
        base.OnModelCreating(b);

        // RequireUniqueEmail (Program.cs) only checks in code, which is racy under concurrent
        // sign-ups. Identity's default "EmailIndex" is NOT unique, so we make it unique here.
        b.Entity<User>(e =>
        {
            e.HasIndex(u => u.NormalizedEmail).HasDatabaseName("EmailIndex").IsUnique();
            e.Property(u => u.UserName).HasMaxLength(50);
            e.Property(u => u.Email).HasMaxLength(255);
        });

        b.Entity<Category>(e =>
        {
            e.HasIndex(c => c.Slug).IsUnique();
            e.HasOne(c => c.Parent)
             .WithMany(c => c.Children)
             .HasForeignKey(c => c.ParentId)
             .OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Shop>(e =>
        {
            e.Property(s => s.Name).HasMaxLength(60);
            e.Property(s => s.Slug).HasMaxLength(ShopSlug.MaxLength);
            e.Property(s => s.Description).HasMaxLength(1000);
            e.Property(s => s.LogoUrl).HasMaxLength(500);
            e.Property(s => s.BannerUrl).HasMaxLength(500);
            e.Property(s => s.City).HasMaxLength(100);
            e.Property(s => s.ContactPhone).HasMaxLength(30);
            e.Property(s => s.Status).HasConversion<string>().HasMaxLength(20);

            // The database, not the code, is what really guarantees a slug is used once
            e.HasIndex(s => s.Slug).IsUnique();
            // Not unique: a user may own several shops. Used to count them.
            e.HasIndex(s => s.OwnerId);

            e.HasOne(s => s.Owner).WithMany(u => u.Shops)
             .HasForeignKey(s => s.OwnerId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Item>(e =>
        {
            e.Property(i => i.Title).HasMaxLength(100);
            e.Property(i => i.Description).HasMaxLength(2000);
            e.Property(i => i.Price).HasPrecision(10, 2);
            // Enums stored as text: more readable in the database than an integer
            e.Property(i => i.Condition).HasConversion<string>().HasMaxLength(30);
            e.Property(i => i.Status).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(i => new { i.Status, i.CreatedAt });

            e.HasOne(i => i.Seller).WithMany(u => u.Items)
             .HasForeignKey(i => i.SellerId).OnDelete(DeleteBehavior.Cascade);
            // Restrict: a shop cannot disappear under its items (ShopsController deletes them explicitly)
            e.HasOne(i => i.Shop).WithMany(s => s.Items)
             .HasForeignKey(i => i.ShopId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(i => i.Category).WithMany()
             .HasForeignKey(i => i.CategoryId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(i => i.Photos).WithOne(p => p.Item)
             .HasForeignKey(p => p.ItemId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Favorite>(e =>
        {
            // Composite key: the database itself prevents favouriting the same item twice
            e.HasKey(f => new { f.UserId, f.ItemId });
            e.HasOne(f => f.User).WithMany()
             .HasForeignKey(f => f.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(f => f.Item).WithMany()
             .HasForeignKey(f => f.ItemId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Offer>(e =>
        {
            e.Property(o => o.Amount).HasPrecision(10, 2);
            e.Property(o => o.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(o => o.ProposedBy).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(o => new { o.ItemId, o.Status });
            // At most one pending offer per buyer and item, enforced by the database itself
            e.HasIndex(o => new { o.ItemId, o.BuyerId }).IsUnique()
             .HasFilter("\"Status\" = 'Pending'");

            e.HasOne(o => o.Item).WithMany()
             .HasForeignKey(o => o.ItemId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(o => o.Buyer).WithMany()
             .HasForeignKey(o => o.BuyerId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Payment>(e =>
        {
            e.Property(p => p.Amount).HasPrecision(10, 2);
            e.Property(p => p.Currency).HasMaxLength(3);
            e.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(p => p.StripeSessionId).HasMaxLength(255);
            e.Property(p => p.StripePaymentIntentId).HasMaxLength(255);
            // The webhook looks a payment up by session id: unique and indexed
            e.HasIndex(p => p.StripeSessionId).IsUnique();
            e.HasIndex(p => new { p.ItemId, p.Status });

            // Restrict: payment history must never disappear because an item or an offer is deleted
            e.HasOne(p => p.Item).WithMany()
             .HasForeignKey(p => p.ItemId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(p => p.Offer).WithMany()
             .HasForeignKey(p => p.OfferId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(p => p.Buyer).WithMany()
             .HasForeignKey(p => p.BuyerId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<StripeWebhookEvent>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(255);
            e.Property(x => x.Type).HasMaxLength(100);
        });

        b.Entity<OutboxEmail>(e =>
        {
            e.Property(m => m.Kind).HasConversion<string>().HasMaxLength(40);
            e.Property(m => m.To).HasMaxLength(255);
            e.Property(m => m.Subject).HasMaxLength(200);
            e.Property(m => m.LastError).HasMaxLength(1000);

            // The worker only looks at mails still to send: a small index on exactly those
            e.HasIndex(m => m.NextAttemptAt).HasFilter("\"SentAt\" IS NULL");
            // "Was a mail of this kind queued for this account recently?" (anti-spam)
            e.HasIndex(m => new { m.UserId, m.Kind, m.CreatedAt });

            // The journal outlives the account: the link is just cleared
            e.HasOne<User>().WithMany()
             .HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.SetNull);
        });
    }
}
