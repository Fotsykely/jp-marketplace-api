using JP.Api.Data;
using JP.Api.Entities;
using JP.Api.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace JP.Api.IntegrationTests;

/// <summary>
/// The AddOfferProposedBy migration on a database that already holds offers, in its OWN database
/// (same container) stopped at the previous migration, like <see cref="AddShopsMigrationTests"/>.
/// </summary>
public class AddOfferProposedByMigrationTests(IntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    private const string PreviousMigration = "20261214182953_AddShops";

    [Fact]
    public async Task AddOfferProposedBy_MarksEveryExistingOfferAsProposedByTheBuyer()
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

            // 1. The schema before counter-offers, with offers in every status
            await migrator.MigrateAsync(PreviousMigration);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "Categories" ("Name", "Slug") VALUES ('Robes', 'robes');

                INSERT INTO "AspNetUsers" ("Id", "UserName", "NormalizedUserName", "Email", "City", "CreatedAt",
                                           "EmailConfirmed", "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount")
                SELECT gen_random_uuid(), n, upper(n), n || '@x.dev', 'Lyon', now(), false, false, false, false, 0
                FROM (VALUES ('alice'), ('bob')) AS t(n);

                INSERT INTO "Shops" ("Id", "OwnerId", "Name", "Slug", "Status", "CreatedAt")
                SELECT gen_random_uuid(), "Id", 'Boutique', 'alice', 'Active', now() FROM "AspNetUsers" WHERE "UserName" = 'alice';

                INSERT INTO "Items" ("Id", "Title", "Description", "Price", "Condition", "Status", "CreatedAt", "CategoryId", "SellerId", "ShopId")
                SELECT gen_random_uuid(), 'Robe ' || k, 'Description', 50, 'Good', 'Available', now(),
                       (SELECT "Id" FROM "Categories" LIMIT 1), s."OwnerId", s."Id"
                FROM "Shops" s CROSS JOIN generate_series(1, 4) k;

                INSERT INTO "Offers" ("Id", "Amount", "Status", "CreatedAt", "ItemId", "BuyerId")
                SELECT gen_random_uuid(), 30, (ARRAY['Pending', 'Accepted', 'Declined', 'Cancelled'])[row_number() OVER ()],
                       now(), i."Id", (SELECT "Id" FROM "AspNetUsers" WHERE "UserName" = 'bob')
                FROM "Items" i;
                """);

            // 2. The migration under test
            await migrator.MigrateAsync();

            // 3. Nothing lost, and the history still reads "the buyer proposed this price"
            var offers = await db.Offers.AsNoTracking().ToListAsync();
            Assert.Equal(4, offers.Count);
            Assert.All(offers, o => Assert.Equal(OfferParty.Buyer, o.ProposedBy));
            Assert.Equal(
                [OfferStatus.Pending, OfferStatus.Accepted, OfferStatus.Declined, OfferStatus.Cancelled], // enum order
                offers.Select(o => o.Status).Order());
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
