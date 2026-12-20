using JP.Api.Data;
using JP.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JP.Api.IntegrationTests;

/// <summary>
/// The keys that sign the links of the e-mails live in the database: a restart (or a second instance) must still
/// read the links mailed before.
/// </summary>
public class DataProtectionTests(IntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    private static IDataProtector ProtectorOf(WebApplicationFactory<Program> factory) =>
        factory.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("links-test");

    [Fact]
    public void AFreshInstance_ReadsWhatAPreviousOneProtected()
    {
        // Two separate hosts on the same database: what a restart looks like. Each one has its own memory, so
        // the second can only read the first one's key from the database.
        using var before = Fixture.Factory.WithWebHostBuilder(_ => { });
        var link = ProtectorOf(before).Protect("reset-password-token");

        using var after = Fixture.Factory.WithWebHostBuilder(_ => { });

        Assert.Equal("reset-password-token", ProtectorOf(after).Unprotect(link));
    }

    [Fact]
    public async Task TheKeyIsStoredInTheDatabase()
    {
        using var factory = Fixture.Factory.WithWebHostBuilder(_ => { });
        ProtectorOf(factory).Protect("anything");   // the first use creates the key

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        Assert.True(await db.DataProtectionKeys.AnyAsync());
    }
}
