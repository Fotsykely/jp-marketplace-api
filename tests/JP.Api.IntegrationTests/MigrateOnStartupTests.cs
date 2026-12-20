using JP.Api.IntegrationTests.Infrastructure;
using Npgsql;

namespace JP.Api.IntegrationTests;

/// <summary>A production deploy starts on an empty database: with the setting on, the API builds the schema itself.</summary>
public class MigrateOnStartupTests(IntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    [Fact]
    public async Task OnAnEmptyDatabase_WithTheSettingOn_TheApiCreatesTheSchemaAtStartup()
    {
        var database = $"startup_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(Fixture.ConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", admin);
            await create.ExecuteNonQueryAsync();
        }
        var connectionString = new NpgsqlConnectionStringBuilder(Fixture.ConnectionString) { Database = database, Pooling = false }.ConnectionString;

        try
        {
            using (var factory = Fixture.Factory.WithWebHostBuilder(b =>
            {
                b.UseSetting("ConnectionStrings:Default", connectionString);
                b.UseSetting("Database:MigrateOnStartup", "true");
            }))
            {
                // Starting the host runs Program.cs, which migrates before serving anything
                using var client = factory.CreateClient();
                var categories = await client.GetAsync("/api/categories");
                Assert.True(categories.IsSuccessStatusCode, "the API answers from the freshly created schema");
            }

            await using var check = new NpgsqlConnection(connectionString);
            await check.OpenAsync();
            await using var tables = new NpgsqlCommand(
                "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_name IN ('Items', 'AspNetUsers', 'DataProtectionKeys')", check);
            Assert.Equal(3L, await tables.ExecuteScalarAsync());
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
