using JP.Api.Data;
using JP.Api.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace JP.Api.IntegrationTests;

/// <summary>
/// The AddShops migration on a database that already holds users and items.
/// Runs in its OWN database (same container), stopped at the previous migration, so the data
/// migration is tested for real instead of on the empty schema the other tests start from.
/// </summary>
public class AddShopsMigrationTests(IntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    private const string PreviousMigration = "20261106075034_AddPayments";

    [Fact]
    public async Task AddShops_GivesEverySellerAShop_AttachesTheirItems_AndLosesNothing()
    {
        var database = $"migration_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(Fixture.ConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", admin);
            await create.ExecuteNonQueryAsync();
        }
        var connectionString = new NpgsqlConnectionStringBuilder(Fixture.ConnectionString) { Database = database, Pooling = false }.ConnectionString;

        try
        {
            var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options;
            await using var db = new AppDbContext(options);
            var migrator = db.GetService<IMigrator>();

            // 1. The schema as it was BEFORE shops, filled with the awkward cases
            await migrator.MigrateAsync(PreviousMigration);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "Categories" ("Name", "Slug") VALUES ('Robes', 'robes');

                INSERT INTO "AspNetUsers" ("Id", "UserName", "NormalizedUserName", "Email", "City", "CreatedAt",
                                           "EmailConfirmed", "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount")
                SELECT gen_random_uuid(), n, upper(n), n || '@x.dev', 'Lyon', now() - (d || ' days')::interval, false, false, false, false, 0
                FROM (VALUES ('bob', 10), ('bob_', 9), ('bob-2', 8), ('Admin', 7), ('a.@', 6),
                             ('Alice.Dupont', 5), ('sans-article', 4)) AS t(n, d);

                INSERT INTO "Items" ("Id", "Title", "Description", "Price", "Condition", "Status", "CreatedAt", "CategoryId", "SellerId")
                SELECT gen_random_uuid(), 'Robe ' || k, 'Description ' || k, 10, 'Good',
                       CASE WHEN k = 2 THEN 'Sold' ELSE 'Available' END, now(),
                       (SELECT "Id" FROM "Categories" LIMIT 1), u."Id"
                FROM "AspNetUsers" u CROSS JOIN generate_series(1, 2) k
                WHERE u."UserName" <> 'sans-article';
                """);

            // 2. The migration under test
            await migrator.MigrateAsync();

            // 3. One active shop per seller; slugs made URL-safe, unique, never reserved
            var shops = await db.Shops.AsNoTracking().Include(s => s.Owner).ToListAsync();
            var slugByUser = shops.ToDictionary(s => s.Owner.UserName!, s => s.Slug);
            Assert.Equal(new Dictionary<string, string>
            {
                ["bob"] = "bob",
                ["bob_"] = "bob-2",          // same slug as "bob": suffixed
                ["bob-2"] = "bob-2-2",       // "bob-2" is now taken by the line above
                ["Admin"] = "admin-2",       // reserved word
                ["a.@"] = "boutique",        // nothing usable left once cleaned
                ["Alice.Dupont"] = "alice-dupont"
            }, slugByUser);                  // "sans-article" has no items: no shop
            Assert.All(shops, s =>
            {
                Assert.Equal(Entities.ShopStatus.Active, s.Status);
                Assert.Equal(s.Owner.UserName, s.Name);
                Assert.Equal("Lyon", s.City);
                Assert.Null(Services.ShopSlug.Validate(s.Slug));
            });

            // 4. Every item is now in the shop of its seller, and none was lost
            var items = await db.Items.AsNoTracking().Include(i => i.Shop).ToListAsync();
            Assert.Equal(12, items.Count); // 6 sellers x 2 items
            Assert.All(items, i => Assert.Equal(i.SellerId, i.Shop.OwnerId));
            Assert.Contains(items, i => i.Status == Entities.ItemStatus.Sold); // statuses untouched
        }
        finally
        {
            await using var admin = new NpgsqlConnection(Fixture.ConnectionString);
            await admin.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
