using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using JP.Api.Data;
using JP.Api.Dtos;
using JP.Api.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JP.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Base class of the integration tests: gives a clean database before each test
/// and small helpers so the tests read like a scenario.
/// </summary>
[Collection(IntegrationCollection.Name)]
public abstract class IntegrationTestBase(IntegrationFixture fixture) : IAsyncLifetime
{
    // Same JSON rules as the API: enums as text ("Reserved" instead of 1)
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private int _userCounter;

    protected IntegrationFixture Fixture => fixture;

    /// <summary>A client with no token (an anonymous visitor).</summary>
    protected HttpClient CreateClient() => fixture.Factory.CreateClient();

    // xUnit creates a new instance of the test class for EVERY test, so this runs before each one
    public Task InitializeAsync() => fixture.ResetDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>The phone number every test user gets unless told otherwise (a phone is needed to reserve or negotiate).</summary>
    protected const string TestPhone = "034 12 345 67";

    /// <summary>
    /// Registers a new user through the API and returns a client that sends their token.
    /// They also give a phone number and have a confirmed e-mail address, like a real user must before
    /// reserving or negotiating; pass <c>withPhone: false</c> or <c>withConfirmedEmail: false</c> to test
    /// what happens without.
    /// The welcome mail that registering queues is removed: it is noise for the tests that count mails, and
    /// the tests about it register through the API themselves.
    /// </summary>
    protected async Task<TestUser> RegisterUserAsync(
        string? userName = null, bool withPhone = true, bool withConfirmedEmail = true)
    {
        userName ??= $"user{++_userCounter}";
        var client = CreateClient();

        var response = await client.PostAsJsonAsync("/api/auth/register",
            new RegisterRequest(userName, $"{userName}@example.com", "Password123!", "Lyon"));
        response.EnsureSuccessStatusCode();

        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>(Json))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);

        await WithDbAsync(async db =>
        {
            await db.OutboxEmails.Where(m => m.UserId == auth.User.Id).ExecuteDeleteAsync();
            // Written straight in the column, like Identity's ConfirmEmail does: the security stamp stays the same
            if (withConfirmedEmail)
                await db.Users.Where(u => u.Id == auth.User.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(u => u.EmailConfirmed, true));
        });

        if (withPhone)
            (await client.PutAsJsonAsync("/api/users/me/contact", new UpdateContactRequest(TestPhone), Json))
                .EnsureSuccessStatusCode();
        return new TestUser(auth.User.Id, userName, client);
    }

    /// <summary>Runs code with a scoped <see cref="AppDbContext"/>, to arrange or inspect the database directly.</summary>
    protected async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> action)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    protected Task WithDbAsync(Func<AppDbContext, Task> action) =>
        WithDbAsync<object?>(async db => { await action(db); return null; });

    /// <summary>Inserts a category straight in the database (the demo seed does not run in tests).</summary>
    protected Task<int> CreateCategoryAsync(string name = "Robes", int? parentId = null) =>
        WithDbAsync(async db =>
        {
            var category = new Category { Name = name, Slug = $"{name.ToLowerInvariant()}-{Guid.NewGuid():N}", ParentId = parentId };
            db.Categories.Add(category);
            await db.SaveChangesAsync();
            return category.Id;
        });

    /// <summary>
    /// Inserts a shop straight in the database: an arrange step that skips the API rules
    /// (limit per user, slug rules), like <see cref="CreateCategoryAsync"/>.
    /// </summary>
    protected Task<Guid> CreateShopAsync(
        TestUser owner, string? slug = null, ShopStatus status = ShopStatus.Active, string? name = null) =>
        WithDbAsync(async db =>
        {
            var shop = new Shop
            {
                OwnerId = owner.Id,
                Name = name ?? $"Boutique de {owner.UserName}",
                Slug = slug ?? $"shop-{Guid.NewGuid():N}",
                Status = status
            };
            db.Shops.Add(shop);
            await db.SaveChangesAsync();
            return shop.Id;
        });

    /// <summary>
    /// The user's first active shop, created on the fly when they have none, so that tests about
    /// something else (offers, payments...) can simply publish items.
    /// </summary>
    protected async Task<Guid> EnsureShopAsync(TestUser owner)
    {
        var existing = await WithDbAsync(db => db.Shops
            .Where(s => s.OwnerId == owner.Id && s.Status == ShopStatus.Active)
            .OrderBy(s => s.CreatedAt)
            .Select(s => (Guid?)s.Id)
            .FirstOrDefaultAsync());
        return existing ?? await CreateShopAsync(owner);
    }

    /// <summary>Creates a listing through the API as the given seller (from their first shop unless told otherwise).</summary>
    protected async Task<ItemDetailDto> CreateItemAsync(
        TestUser seller, int categoryId, decimal price = 50m, string title = "Robe fleurie", Guid? shopId = null)
    {
        var response = await seller.Client.PostAsJsonAsync("/api/items",
            new CreateItemRequest(title, "Une belle robe en très bon état.", price, "Zara", "M",
                ItemCondition.VeryGood, categoryId, shopId ?? await EnsureShopAsync(seller), null), Json);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ItemDetailDto>(Json))!;
    }

    /// <summary>Makes an offer through the API as the given buyer and asserts it was created.</summary>
    protected async Task<OfferDto> MakeOfferAsync(TestUser buyer, Guid itemId, decimal amount)
    {
        var response = await buyer.Client.PostAsJsonAsync($"/api/items/{itemId}/offers",
            new CreateOfferRequest(amount), Json);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<OfferDto>(Json))!;
    }

    /// <summary>The seller accepts an offer through the API (the item becomes Reserved).</summary>
    protected async Task<OfferDto> AcceptOfferAsync(TestUser seller, Guid offerId)
    {
        var response = await seller.Client.PostAsync($"/api/offers/{offerId}/accept", null);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<OfferDto>(Json))!;
    }

    /// <summary>Full arrangement: a listing with an accepted offer, so the item is Reserved.</summary>
    protected async Task<(ItemDetailDto Item, OfferDto Offer)> CreateReservedItemAsync(
        TestUser seller, TestUser buyer, int categoryId, decimal price = 50m, decimal offerAmount = 40m,
        Guid? shopId = null)
    {
        var item = await CreateItemAsync(seller, categoryId, price, shopId: shopId);
        var offer = await MakeOfferAsync(buyer, item.Id, offerAmount);
        var accepted = await AcceptOfferAsync(seller, offer.Id);
        return (item, accepted);
    }

    /// <summary>Reads the current status of an item straight from the database.</summary>
    protected Task<ItemStatus> GetItemStatusAsync(Guid itemId) =>
        WithDbAsync(db => Task.FromResult(db.Items.Single(i => i.Id == itemId).Status));

    /// <summary>Forces an item status in the database (arrange step, bypassing the API rules).</summary>
    protected Task SetItemStatusAsync(Guid itemId, ItemStatus status) =>
        WithDbAsync(async db =>
        {
            db.Items.Single(i => i.Id == itemId).Status = status;
            await db.SaveChangesAsync();
        });
}

/// <summary>A registered user plus an HTTP client already carrying their token.</summary>
public record TestUser(Guid Id, string UserName, HttpClient Client);
