using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using JP.Api.Data;
using JP.Api.Dtos;
using JP.Api.Entities;
using JP.Api.IntegrationTests.Infrastructure;
using JP.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JP.Api.IntegrationTests;

/// <summary>Shops: creation limit, slugs, public storefront, ownership, pause, deletion and images.</summary>
public class ShopsTests(IntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    private static CreateShopRequest NewShop(
        string slug = "mialy", string name = "Boutique de Mialy",
        string? description = null, string? city = null, string? phone = null) =>
        new(name, slug, description, city, phone);

    private Task<HttpResponseMessage> PostShopAsync(TestUser user, CreateShopRequest request) =>
        user.Client.PostAsJsonAsync("/api/shops", request, Json);

    /// <summary>Creates a shop through the API and asserts it worked.</summary>
    private async Task<ShopDto> CreateShopViaApiAsync(TestUser user, string slug = "mialy")
    {
        var response = await PostShopAsync(user, NewShop(slug));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ShopDto>(Json))!;
    }

    private static async Task<string?> ReadTitleAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString();

    private static UpdateShopRequest NewUpdate(
        string slug = "mialy", string name = "Nouveau nom", string? description = "Nouvelle description",
        string? city = "Antananarivo", string? phone = "0341234567") =>
        new(name, slug, description, city, phone);

    private async Task<PagedResult<ItemSummaryDto>> SearchItemsAsync(string queryString = "")
    {
        var response = await CreateClient().GetAsync($"/api/items{queryString}");
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PagedResult<ItemSummaryDto>>(Json))!;
    }

    /// <summary>A reserved item of the given shop plus a pending payment row, as if the buyer had opened the Stripe page.</summary>
    private async Task<(ItemDetailDto Item, string SessionId)> ArrangePendingPaymentAsync(
        TestUser seller, TestUser buyer, Guid shopId, string sessionId)
    {
        var (item, offer) = await CreateReservedItemAsync(seller, buyer, await CreateCategoryAsync(), shopId: shopId);
        await WithDbAsync(async db =>
        {
            db.Payments.Add(new Payment
            {
                ItemId = item.Id, OfferId = offer.Id, BuyerId = buyer.Id,
                Amount = offer.Amount, Currency = "eur", StripeSessionId = sessionId
            });
            await db.SaveChangesAsync();
        });
        return (item, sessionId);
    }

    // A few bytes starting with a real signature: enough for the API's magic-bytes check
    private static byte[] FakeJpeg(int size = 16) => Filled(size, 0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, 0x4A, 0x46, 0x49, 0x46);
    private static byte[] FakePng(int size = 16) => Filled(size, 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A);
    private static byte[] FakeWebP(int size = 16) =>
        Filled(size, (byte)'R', (byte)'I', (byte)'F', (byte)'F', 0, 0, 0, 0, (byte)'W', (byte)'E', (byte)'B', (byte)'P');

    private static byte[] Filled(int size, params byte[] start)
    {
        var bytes = new byte[Math.Max(size, start.Length)];
        start.CopyTo(bytes, 0);
        return bytes;
    }

    private static MultipartFormDataContent Upload(byte[] bytes, string fileName = "image.jpg")
    {
        var content = new MultipartFormDataContent();
        content.Add(new ByteArrayContent(bytes), "file", fileName);
        return content;
    }

    private async Task<string> UploadImageOkAsync(TestUser owner, Guid shopId, string kind, byte[] bytes)
    {
        var response = await owner.Client.PostAsync($"/api/shops/{shopId}/{kind}", Upload(bytes));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ShopImageDto>(Json))!.Url;
    }

    private async Task<ShopDto> GetOwnedShopAsync(TestUser owner, Guid shopId) =>
        (await owner.Client.GetFromJsonAsync<MyShopsDto>("/api/users/me/shops", Json))!.Shops.Single(s => s.Id == shopId);

    private async Task<HttpStatusCode> FetchAsync(string url) => (await CreateClient().GetAsync(url)).StatusCode;

    private async Task<SlugAvailabilityDto> CheckSlugAsync(string slug)
    {
        var response = await CreateClient().GetAsync($"/api/shops/slug-available?slug={Uri.EscapeDataString(slug)}");
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SlugAvailabilityDto>(Json))!;
    }

    /// <summary>
    /// A client for the same user, talking to a second API instance configured with another limit.
    /// Proves the limit is a setting ("Shops:MaxPerUser"), not a constant in the code.
    /// </summary>
    private HttpClient ClientWithMaxShops(TestUser user, int max)
    {
        var client = Fixture.Factory
            .WithWebHostBuilder(b => b.UseSetting("Shops:MaxPerUser", max.ToString()))
            .CreateClient();
        // Same signing key and issuer on both instances: the token is valid on the second one too
        client.DefaultRequestHeaders.Authorization = user.Client.DefaultRequestHeaders.Authorization;
        return client;
    }

    // ---------- Create ----------

    [Fact]
    public async Task Create_AsLoggedInUser_Returns201_WithTheOwnerView()
    {
        var owner = await RegisterUserAsync("mialy");

        var response = await PostShopAsync(owner, NewShop(
            description: "Vêtements de seconde main", city: "Toamasina", phone: "+261 34 12 345 67"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("/api/shops/mialy", response.Headers.Location!.AbsolutePath);
        var shop = (await response.Content.ReadFromJsonAsync<ShopDto>(Json))!;
        Assert.Equal("Boutique de Mialy", shop.Name);
        Assert.Equal("mialy", shop.Slug);
        Assert.Equal("Vêtements de seconde main", shop.Description);
        Assert.Equal("Toamasina", shop.City);
        Assert.Equal("+261 34 12 345 67", shop.ContactPhone);
        Assert.Equal(ShopStatus.Active, shop.Status);
        Assert.Equal(0, shop.AvailableItemsCount);
        Assert.Null(shop.LogoUrl);
        Assert.Null(shop.BannerUrl);

        // The owner is the logged-in user (token), never something the client sends
        var stored = await WithDbAsync(db => Task.FromResult(db.Shops.Single()));
        Assert.Equal(owner.Id, stored.OwnerId);
    }

    [Fact]
    public async Task Create_WithoutToken_Returns401()
    {
        var response = await CreateClient().PostAsJsonAsync("/api/shops", NewShop(), Json);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Create_WithoutCity_UsesTheOwnersCity()
    {
        var owner = await RegisterUserAsync(); // registered with City = "Lyon"

        var shop = await CreateShopViaApiAsync(owner);

        Assert.Equal("Lyon", shop.City);
    }

    [Fact]
    public async Task Create_TrimsTextAndStoresBlankOptionalFieldsAsNull()
    {
        var owner = await RegisterUserAsync();

        var response = await PostShopAsync(owner, NewShop(name: "  Boutique de Mialy  ", description: "   ", phone: ""));

        var shop = (await response.Content.ReadFromJsonAsync<ShopDto>(Json))!;
        Assert.Equal("Boutique de Mialy", shop.Name);
        Assert.Null(shop.Description);
        Assert.Null(shop.ContactPhone);
    }

    [Theory]
    [InlineData("a", null, null)]                  // name too short
    [InlineData("   ", null, null)]                // name is only spaces
    [InlineData("Ok", "toolong", null)]            // description over 1000 characters (see below)
    [InlineData("Ok", null, "call me maybe")]      // not a phone number
    public async Task Create_WithInvalidFields_Returns400(string name, string? description, string? phone)
    {
        var owner = await RegisterUserAsync();
        if (description == "toolong") description = new string('x', 1001);

        var response = await PostShopAsync(owner, NewShop(name: name, description: description, phone: phone));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("ab")]          // too short
    [InlineData("Mialy")]       // uppercase
    [InlineData("mialy shop")]  // space
    [InlineData("-mialy")]      // leading dash
    [InlineData("mia--ly")]     // doubled dash
    public async Task Create_WithMalformedSlug_Returns400(string slug)
    {
        var owner = await RegisterUserAsync();

        var response = await PostShopAsync(owner, NewShop(slug));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await WithDbAsync(db => Task.FromResult(db.Shops.ToList())));
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("api")]
    [InlineData("compte")]
    [InlineData("vendre")]
    [InlineData("catalogue")]
    [InlineData("connexion")]
    [InlineData("inscription")]
    [InlineData("aide")]
    public async Task Create_WithReservedSlug_Returns400(string slug)
    {
        var owner = await RegisterUserAsync();

        var response = await PostShopAsync(owner, NewShop(slug));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Create_WithASlugTakenByAnotherUser_Returns409()
    {
        var alice = await RegisterUserAsync("alice");
        var bob = await RegisterUserAsync("bob");
        await CreateShopViaApiAsync(alice, "mialy");

        var response = await PostShopAsync(bob, NewShop("mialy"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(1, await WithDbAsync(db => Task.FromResult(db.Shops.Count())));
    }

    // ---------- Limit ----------

    [Fact]
    public async Task Create_ThirdShop_WhenTheLimitIsTwo_Returns409WithAClearMessage()
    {
        var owner = await RegisterUserAsync();
        await CreateShopViaApiAsync(owner, "premiere");
        await CreateShopViaApiAsync(owner, "seconde");

        var response = await PostShopAsync(owner, NewShop("troisieme"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("limite de 2 boutiques", await ReadTitleAsync(response));
        Assert.Equal(2, await WithDbAsync(db => Task.FromResult(db.Shops.Count())));
    }

    [Fact]
    public async Task Create_PausedShopsCountInTheLimit()
    {
        var owner = await RegisterUserAsync();
        await CreateShopAsync(owner, status: ShopStatus.Paused);
        await CreateShopAsync(owner, status: ShopStatus.Paused);

        var response = await PostShopAsync(owner, NewShop());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Create_WhenTheLimitSettingIsRaisedToThree_AllowsAThirdShop_WithoutAnyCodeChange()
    {
        var owner = await RegisterUserAsync();
        await CreateShopAsync(owner);
        await CreateShopAsync(owner);
        using var generous = ClientWithMaxShops(owner, 3);

        var response = await generous.PostAsJsonAsync("/api/shops", NewShop("troisieme"), Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Create_TheLimitIsPerUser_AnotherUsersShopsDoNotCount()
    {
        var alice = await RegisterUserAsync("alice");
        var bob = await RegisterUserAsync("bob");
        await CreateShopAsync(alice);
        await CreateShopAsync(alice);

        var response = await PostShopAsync(bob, NewShop());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Create_SimultaneousRequests_NeverGoBeyondTheLimit()
    {
        var owner = await RegisterUserAsync();

        // Six requests at once, each with its own slug: without a lock they could all see "0 shops"
        var responses = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(i => PostShopAsync(owner, NewShop($"boutique-{i}"))));

        Assert.Equal(2, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(4, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(2, await WithDbAsync(db => Task.FromResult(db.Shops.Count())));
    }

    [Fact]
    public async Task Create_SameSlugAtTheSameTimeFromTwoUsers_OnlyOneWins()
    {
        var alice = await RegisterUserAsync("alice");
        var bob = await RegisterUserAsync("bob");

        var responses = await Task.WhenAll(
            PostShopAsync(alice, NewShop("mialy")),
            PostShopAsync(bob, NewShop("mialy")));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict)); // the unique index, not a 500
    }

    // ---------- Public storefront ----------

    [Fact]
    public async Task GetBySlug_ReturnsThePublicStorefront_WithoutToken_CountingOnlyAvailableItems()
    {
        var owner = await RegisterUserAsync("mialy");
        var shop = await CreateShopViaApiAsync(owner);
        var categoryId = await CreateCategoryAsync();
        await CreateItemAsync(owner, categoryId, shopId: shop.Id);
        await CreateItemAsync(owner, categoryId, shopId: shop.Id);
        var reserved = await CreateItemAsync(owner, categoryId, shopId: shop.Id);
        await SetItemStatusAsync(reserved.Id, ItemStatus.Reserved);

        var response = await CreateClient().GetAsync("/api/shops/mialy");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var storefront = (await response.Content.ReadFromJsonAsync<PublicShopDto>(Json))!;
        Assert.Equal(shop.Id, storefront.Id);
        Assert.Equal("Boutique de Mialy", storefront.Name);
        Assert.Equal(2, storefront.AvailableItemsCount);
        Assert.Equal(shop.CreatedAt, storefront.CreatedAt);
    }

    [Fact]
    public async Task GetBySlug_WithUnknownSlug_Returns404()
    {
        var response = await CreateClient().GetAsync("/api/shops/does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetBySlug_NeverExposesThePrivateOwnerData()
    {
        var owner = await RegisterUserAsync("mialy");
        await CreateShopViaApiAsync(owner);

        var json = await CreateClient().GetStringAsync("/api/shops/mialy");

        Assert.DoesNotContain("ownerId", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("email", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task List_ReturnsTheActiveShopsOnly_Paginated()
    {
        var owner = await RegisterUserAsync();
        var other = await RegisterUserAsync();
        await CreateShopAsync(owner, "premiere");
        await CreateShopAsync(owner, "seconde", ShopStatus.Paused);
        await CreateShopAsync(other, "troisieme");

        var response = await CreateClient().GetAsync("/api/shops?page=1&pageSize=1");
        var firstPage = (await response.Content.ReadFromJsonAsync<PagedResult<ShopListItemDto>>(Json))!;
        var secondPage = (await CreateClient().GetFromJsonAsync<PagedResult<ShopListItemDto>>("/api/shops?page=2&pageSize=1", Json))!;

        Assert.Equal(2, firstPage.TotalCount); // the paused one is not listed
        Assert.Equal(["premiere", "troisieme"], firstPage.Items.Concat(secondPage.Items).Select(s => s.Slug));
    }

    // ---------- Slug availability ----------

    [Fact]
    public async Task SlugAvailable_FreeSlug_IsAvailable()
    {
        var result = await CheckSlugAsync("mialy");

        Assert.True(result.Available);
        Assert.Null(result.Reason);
        Assert.Null(result.Suggestion);
    }

    [Fact]
    public async Task SlugAvailable_TakenSlug_SuggestsTheFirstFreeSuffix()
    {
        var owner = await RegisterUserAsync();
        await CreateShopAsync(owner, "mialy");
        var other = await RegisterUserAsync();
        await CreateShopAsync(other, "mialy-2");

        var result = await CheckSlugAsync("mialy");

        Assert.False(result.Available);
        Assert.Equal(SlugProblem.Taken, result.Reason);
        Assert.Equal("mialy-3", result.Suggestion);
    }

    [Fact]
    public async Task SlugAvailable_ReservedWord_SuggestsASuffixedVersion()
    {
        var result = await CheckSlugAsync("admin");

        Assert.False(result.Available);
        Assert.Equal(SlugProblem.Reserved, result.Reason);
        Assert.Equal("admin-2", result.Suggestion);
    }

    [Fact]
    public async Task SlugAvailable_MalformedSlug_SuggestsACleanedUpVersion()
    {
        var result = await CheckSlugAsync("Boutique de Mélanie");

        Assert.False(result.Available);
        Assert.Equal(SlugProblem.Invalid, result.Reason);
        Assert.Equal("boutique-de-melanie", result.Suggestion);
    }

    [Fact]
    public async Task SlugAvailable_NothingUsableInTheText_HasNoSuggestion()
    {
        var result = await CheckSlugAsync("!!!");

        Assert.False(result.Available);
        Assert.Equal(SlugProblem.Invalid, result.Reason);
        Assert.Null(result.Suggestion);
    }

    [Fact]
    public async Task SlugAvailable_WithoutTheSlugParameter_Returns400()
    {
        var response = await CreateClient().GetAsync("/api/shops/slug-available");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---------- My shops ----------

    [Fact]
    public async Task GetMyShops_ReturnsEveryStatus_WithTheLimitAndHowManyAreUsed()
    {
        var me = await RegisterUserAsync("alice");
        var other = await RegisterUserAsync("bob");
        await CreateShopAsync(me, "active-shop");
        await CreateShopAsync(me, "paused-shop", ShopStatus.Paused);
        await CreateShopAsync(other, "not-mine");

        var response = await me.Client.GetAsync("/api/users/me/shops");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var mine = (await response.Content.ReadFromJsonAsync<MyShopsDto>(Json))!;
        Assert.Equal(2, mine.Limit);
        Assert.Equal(2, mine.Used);
        Assert.Equal(["active-shop", "paused-shop"], mine.Shops.Select(s => s.Slug));
        Assert.Equal([ShopStatus.Active, ShopStatus.Paused], mine.Shops.Select(s => s.Status));
    }

    [Fact]
    public async Task GetMyShops_ForSomeoneWithoutShop_ReturnsAnEmptyListAndTheLimit()
    {
        var me = await RegisterUserAsync();

        var mine = (await me.Client.GetFromJsonAsync<MyShopsDto>("/api/users/me/shops", Json))!;

        Assert.Empty(mine.Shops);
        Assert.Equal(0, mine.Used);
        Assert.Equal(2, mine.Limit);
    }

    [Fact]
    public async Task GetMyShops_WithoutToken_Returns401()
    {
        var response = await CreateClient().GetAsync("/api/users/me/shops");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ---------- Update ----------

    [Fact]
    public async Task Update_AsOwner_ChangesEveryField_AndReturnsTheShop()
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner, "mialy");

        var response = await owner.Client.PutAsJsonAsync($"/api/shops/{shop.Id}",
            NewUpdate(slug: "nouveau-slug", name: "  Nouveau nom  "), Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = (await response.Content.ReadFromJsonAsync<ShopDto>(Json))!;
        Assert.Equal("Nouveau nom", updated.Name); // trimmed
        Assert.Equal("nouveau-slug", updated.Slug);
        Assert.Equal("Nouvelle description", updated.Description);
        Assert.Equal("Antananarivo", updated.City);
        Assert.Equal("0341234567", updated.ContactPhone);
        Assert.NotNull(updated.UpdatedAt);
    }

    [Fact]
    public async Task Update_KeepingTheSameSlug_IsNotAClash()
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner, "mialy");

        var response = await owner.Client.PutAsJsonAsync($"/api/shops/{shop.Id}", NewUpdate(slug: "mialy"), Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Update_WithoutCity_ClearsIt_ItDoesNotFallBackToTheOwnersCity()
    {
        var owner = await RegisterUserAsync(); // City = "Lyon"
        var shop = await CreateShopViaApiAsync(owner);

        var response = await owner.Client.PutAsJsonAsync($"/api/shops/{shop.Id}", NewUpdate(city: null), Json);

        var updated = (await response.Content.ReadFromJsonAsync<ShopDto>(Json))!;
        Assert.Null(updated.City);
    }

    [Fact]
    public async Task Update_ChangingTheSlug_MakesTheOldUrlAnswer404_NoRedirectInV1()
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner, "ancien");

        await owner.Client.PutAsJsonAsync($"/api/shops/{shop.Id}", NewUpdate(slug: "nouveau"), Json);

        Assert.Equal(HttpStatusCode.NotFound, (await CreateClient().GetAsync("/api/shops/ancien")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CreateClient().GetAsync("/api/shops/nouveau")).StatusCode);
    }

    [Fact]
    public async Task Update_ToASlugTakenByAnotherShop_Returns409()
    {
        var alice = await RegisterUserAsync("alice");
        var bob = await RegisterUserAsync("bob");
        await CreateShopViaApiAsync(alice, "alice-shop");
        var bobsShop = await CreateShopViaApiAsync(bob, "bob-shop");

        var response = await bob.Client.PutAsJsonAsync($"/api/shops/{bobsShop.Id}", NewUpdate(slug: "alice-shop"), Json);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Theory]
    [InlineData("Bad Slug")]
    [InlineData("ab")]
    [InlineData("admin")]
    public async Task Update_ToAMalformedOrReservedSlug_Returns400(string slug)
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner, "mialy");

        var response = await owner.Client.PutAsJsonAsync($"/api/shops/{shop.Id}", NewUpdate(slug: slug), Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Update_ByAnotherUser_Returns403_AndChangesNothing()
    {
        var owner = await RegisterUserAsync("alice");
        var intruder = await RegisterUserAsync("mallory");
        var shop = await CreateShopViaApiAsync(owner, "mialy");

        var response = await intruder.Client.PutAsJsonAsync($"/api/shops/{shop.Id}", NewUpdate(slug: "hacked"), Json);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var stored = await WithDbAsync(db => Task.FromResult(db.Shops.Single()));
        Assert.Equal("mialy", stored.Slug);
        Assert.Equal("Boutique de Mialy", stored.Name);
    }

    [Fact]
    public async Task Update_WithoutToken_Returns401()
    {
        var response = await CreateClient().PutAsJsonAsync($"/api/shops/{Guid.NewGuid()}", NewUpdate(), Json);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Update_UnknownShop_Returns404()
    {
        var owner = await RegisterUserAsync();

        var response = await owner.Client.PutAsJsonAsync($"/api/shops/{Guid.NewGuid()}", NewUpdate(), Json);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---------- Pause and resume ----------

    [Fact]
    public async Task Pause_HidesTheStorefrontAndTheItems_AndResumeBringsThemBack()
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner, "mialy");
        var categoryId = await CreateCategoryAsync();
        await CreateItemAsync(owner, categoryId, shopId: shop.Id);
        Assert.Single((await SearchItemsAsync()).Items);

        var pause = await owner.Client.PostAsync($"/api/shops/{shop.Id}/pause", null);

        Assert.Equal(HttpStatusCode.NoContent, pause.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CreateClient().GetAsync("/api/shops/mialy")).StatusCode);
        Assert.Empty((await SearchItemsAsync()).Items);
        Assert.Empty((await SearchItemsAsync($"?shopId={shop.Id}")).Items);

        var resume = await owner.Client.PostAsync($"/api/shops/{shop.Id}/resume", null);

        Assert.Equal(HttpStatusCode.NoContent, resume.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CreateClient().GetAsync("/api/shops/mialy")).StatusCode);
        Assert.Single((await SearchItemsAsync()).Items);
    }

    [Fact]
    public async Task Pause_StillShowsTheShopToItsOwner_AsPaused()
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner);

        await owner.Client.PostAsync($"/api/shops/{shop.Id}/pause", null);

        var mine = (await owner.Client.GetFromJsonAsync<MyShopsDto>("/api/users/me/shops", Json))!;
        Assert.Equal(ShopStatus.Paused, Assert.Single(mine.Shops).Status);
    }

    [Fact]
    public async Task PauseAndResume_AreIdempotent()
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.PostAsync($"/api/shops/{shop.Id}/resume", null)).StatusCode); // already active
        await owner.Client.PostAsync($"/api/shops/{shop.Id}/pause", null);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.PostAsync($"/api/shops/{shop.Id}/pause", null)).StatusCode); // already paused
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("resume")]
    public async Task PauseAndResume_ByAnotherUser_Return403_AndChangeNothing(string action)
    {
        var owner = await RegisterUserAsync("alice");
        var intruder = await RegisterUserAsync("mallory");
        var shop = await CreateShopViaApiAsync(owner);
        if (action == "resume") await owner.Client.PostAsync($"/api/shops/{shop.Id}/pause", null);
        var statusBefore = await WithDbAsync(db => Task.FromResult(db.Shops.Single().Status));

        var response = await intruder.Client.PostAsync($"/api/shops/{shop.Id}/{action}", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(statusBefore, await WithDbAsync(db => Task.FromResult(db.Shops.Single().Status)));
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("resume")]
    public async Task PauseAndResume_WithoutToken_Return401_AndUnknownShopReturns404(string action)
    {
        var owner = await RegisterUserAsync();

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await CreateClient().PostAsync($"/api/shops/{Guid.NewGuid()}/{action}", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await owner.Client.PostAsync($"/api/shops/{Guid.NewGuid()}/{action}", null)).StatusCode);
    }

    [Fact]
    public async Task Pause_RefusesNewOffers_Returns409()
    {
        var seller = await RegisterUserAsync("alice");
        var buyer = await RegisterUserAsync("bob");
        var shop = await CreateShopViaApiAsync(seller);
        var item = await CreateItemAsync(seller, await CreateCategoryAsync(), price: 50m, shopId: shop.Id);
        await seller.Client.PostAsync($"/api/shops/{shop.Id}/pause", null);

        var response = await buyer.Client.PostAsJsonAsync($"/api/items/{item.Id}/offers", new CreateOfferRequest(40m), Json);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Pause_LeavesAReservationInProgressUntouched_AndItsPaymentStillCompletes()
    {
        var seller = await RegisterUserAsync("alice");
        var buyer = await RegisterUserAsync("bob");
        var shop = await CreateShopViaApiAsync(seller);
        var (item, sessionId) = await ArrangePendingPaymentAsync(seller, buyer, shop.Id, "cs_test_paused_shop");

        await seller.Client.PostAsync($"/api/shops/{shop.Id}/pause", null);

        // The reservation is still there, and the item can still be read by whoever has the link
        Assert.Equal(ItemStatus.Reserved, await GetItemStatusAsync(item.Id));
        Assert.Equal(HttpStatusCode.OK, (await CreateClient().GetAsync($"/api/items/{item.Id}")).StatusCode);

        // Stripe confirms the payment while the shop is paused: the sale goes through
        var payload = StripeTestEvents.EventJson("evt_paused_shop", "checkout.session.completed",
            sessionId, "paid", "pi_paused_shop");
        var webhook = await StripeTestEvents.PostWebhookAsync(CreateClient(), payload, StripeTestEvents.Sign(payload));

        Assert.Equal(HttpStatusCode.OK, webhook.StatusCode);
        Assert.Equal(ItemStatus.Sold, await GetItemStatusAsync(item.Id));
    }

    // ---------- Catalogue filter ----------

    [Fact]
    public async Task Catalogue_FilteredByShopId_ReturnsOnlyThatShopsItems()
    {
        var owner = await RegisterUserAsync();
        var categoryId = await CreateCategoryAsync();
        var first = await CreateShopAsync(owner);
        var second = await CreateShopAsync(owner);
        await CreateItemAsync(owner, categoryId, title: "Dans la première", shopId: first);
        await CreateItemAsync(owner, categoryId, title: "Dans la seconde", shopId: second);

        var result = await SearchItemsAsync($"?shopId={second}");

        Assert.Equal("Dans la seconde", Assert.Single(result.Items).Title);
        Assert.Equal(2, (await SearchItemsAsync()).TotalCount); // without the filter, both show
    }

    // ---------- Delete ----------

    [Fact]
    public async Task Delete_AnEmptyShop_Returns204_AndFreesTheSlugAndTheLimit()
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner, "premiere");
        await CreateShopViaApiAsync(owner, "seconde"); // the limit (2) is reached

        var response = await owner.Client.DeleteAsync($"/api/shops/{shop.Id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CreateClient().GetAsync("/api/shops/premiere")).StatusCode);
        // Room again, and the slug can be reused
        Assert.Equal(HttpStatusCode.Created, (await PostShopAsync(owner, NewShop("premiere"))).StatusCode);
    }

    [Fact]
    public async Task Delete_RemovesTheAvailableItemsOfTheShop_WithTheirOffersAndFavourites_AndNothingElse()
    {
        var owner = await RegisterUserAsync("alice");
        var buyer = await RegisterUserAsync("bob");
        var categoryId = await CreateCategoryAsync();
        var doomed = await CreateShopAsync(owner);
        var kept = await CreateShopAsync(owner);
        var offered = await CreateItemAsync(owner, categoryId, title: "Avec offre", shopId: doomed);
        var favourited = await CreateItemAsync(owner, categoryId, title: "En favori", shopId: doomed);
        var survivor = await CreateItemAsync(owner, categoryId, title: "Autre boutique", shopId: kept);
        await MakeOfferAsync(buyer, offered.Id, 40m);
        await buyer.Client.PostAsync($"/api/items/{favourited.Id}/favorite", null);

        var response = await owner.Client.DeleteAsync($"/api/shops/{doomed}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var (items, offers, favourites) = await WithDbAsync(async db => (
            db.Items.Select(i => i.Id).ToList(), db.Offers.Count(), db.Favorites.Count()));
        Assert.Equal([survivor.Id], items);
        Assert.Equal(0, offers);
        Assert.Equal(0, favourites);
    }

    [Fact]
    public async Task Delete_WithAReservedItem_Returns409_AndKeepsEverything_IncludingTheAvailableItems()
    {
        var seller = await RegisterUserAsync("alice");
        var buyer = await RegisterUserAsync("bob");
        var shop = await CreateShopViaApiAsync(seller);
        var categoryId = await CreateCategoryAsync();
        await CreateReservedItemAsync(seller, buyer, categoryId, shopId: shop.Id);
        await CreateItemAsync(seller, categoryId, title: "Encore disponible", shopId: shop.Id);

        var response = await seller.Client.DeleteAsync($"/api/shops/{shop.Id}");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("pause", await ReadTitleAsync(response)); // the message points to the alternative
        Assert.Equal(1, await WithDbAsync(db => Task.FromResult(db.Shops.Count())));
        Assert.Equal(2, await WithDbAsync(db => Task.FromResult(db.Items.Count()))); // all or nothing
    }

    [Fact]
    public async Task Delete_WithAPaidItem_Returns409()
    {
        var seller = await RegisterUserAsync("alice");
        var buyer = await RegisterUserAsync("bob");
        var shop = await CreateShopViaApiAsync(seller);
        var (item, sessionId) = await ArrangePendingPaymentAsync(seller, buyer, shop.Id, "cs_test_paid");
        var payload = StripeTestEvents.EventJson("evt_paid", "checkout.session.completed", sessionId, "paid", "pi_paid");
        await StripeTestEvents.PostWebhookAsync(CreateClient(), payload, StripeTestEvents.Sign(payload));
        Assert.Equal(ItemStatus.Sold, await GetItemStatusAsync(item.Id));

        var response = await seller.Client.DeleteAsync($"/api/shops/{shop.Id}");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(1, await WithDbAsync(db => Task.FromResult(db.Shops.Count())));
    }

    [Fact]
    public async Task Delete_WithAnItemThatHadAnExpiredPaymentAttempt_Returns409_BecausePaymentHistoryIsKept()
    {
        var seller = await RegisterUserAsync("alice");
        var buyer = await RegisterUserAsync("bob");
        var shop = await CreateShopViaApiAsync(seller);
        var (item, sessionId) = await ArrangePendingPaymentAsync(seller, buyer, shop.Id, "cs_test_expired");
        var payload = StripeTestEvents.EventJson("evt_expired", "checkout.session.expired", sessionId, "unpaid", "pi_expired");
        await StripeTestEvents.PostWebhookAsync(CreateClient(), payload, StripeTestEvents.Sign(payload));
        // The item stays reserved after Stripe's expiry; the seller then puts it back on sale
        (await seller.Client.PostAsync($"/api/items/{item.Id}/cancel-reservation", null)).EnsureSuccessStatusCode();
        Assert.Equal(ItemStatus.Available, await GetItemStatusAsync(item.Id)); // back on sale, but a payment row exists

        var response = await seller.Client.DeleteAsync($"/api/shops/{shop.Id}");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Delete_ByAnotherUser_Returns403_AndKeepsEverything()
    {
        var owner = await RegisterUserAsync("alice");
        var intruder = await RegisterUserAsync("mallory");
        var shop = await CreateShopViaApiAsync(owner);
        await CreateItemAsync(owner, await CreateCategoryAsync(), shopId: shop.Id);

        var response = await intruder.Client.DeleteAsync($"/api/shops/{shop.Id}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(1, await WithDbAsync(db => Task.FromResult(db.Shops.Count())));
        Assert.Equal(1, await WithDbAsync(db => Task.FromResult(db.Items.Count())));
    }

    [Fact]
    public async Task Delete_WithoutToken_Returns401_AndUnknownShopReturns404()
    {
        var owner = await RegisterUserAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await CreateClient().DeleteAsync($"/api/shops/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.DeleteAsync($"/api/shops/{Guid.NewGuid()}")).StatusCode);
    }

    // ---------- The owner's view of the shop's items ----------

    private async Task<PagedResult<ItemSummaryDto>> GetShopItemsAsync(TestUser user, Guid shopId, string query = "")
    {
        var response = await user.Client.GetAsync($"/api/shops/{shopId}/items{query}");
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PagedResult<ItemSummaryDto>>(Json))!;
    }

    [Fact]
    public async Task ListItems_AsOwner_ReturnsEveryStatus_NewestFirst_OfThisShopOnly()
    {
        var owner = await RegisterUserAsync();
        var categoryId = await CreateCategoryAsync();
        var shop = await CreateShopAsync(owner);
        var otherShop = await CreateShopAsync(owner);
        var available = await CreateItemAsync(owner, categoryId, title: "Disponible", shopId: shop);
        var reserved = await CreateItemAsync(owner, categoryId, title: "Réservé", shopId: shop);
        var sold = await CreateItemAsync(owner, categoryId, title: "Vendu", shopId: shop);
        await CreateItemAsync(owner, categoryId, title: "Autre boutique", shopId: otherShop);
        await SetItemStatusAsync(reserved.Id, ItemStatus.Reserved);
        await SetItemStatusAsync(sold.Id, ItemStatus.Sold);

        var result = await GetShopItemsAsync(owner, shop);

        Assert.Equal(3, result.TotalCount);
        Assert.Equal(["Vendu", "Réservé", "Disponible"], result.Items.Select(i => i.Title)); // newest first
        Assert.Equal(
            [ItemStatus.Sold, ItemStatus.Reserved, ItemStatus.Available], result.Items.Select(i => i.Status));
        Assert.All(result.Items, i => Assert.NotNull(i.Shop));
    }

    [Fact]
    public async Task ListItems_OfAPausedShop_StillWorksForTheOwner_WhileTheCatalogueHidesThem()
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner);
        await CreateItemAsync(owner, await CreateCategoryAsync(), shopId: shop.Id);
        await owner.Client.PostAsync($"/api/shops/{shop.Id}/pause", null);

        Assert.Empty((await SearchItemsAsync()).Items);
        Assert.Single((await GetShopItemsAsync(owner, shop.Id)).Items);
    }

    [Fact]
    public async Task ListItems_IsPaginated()
    {
        var owner = await RegisterUserAsync();
        var categoryId = await CreateCategoryAsync();
        var shop = await CreateShopAsync(owner);
        foreach (var title in new[] { "Premier", "Deuxième", "Troisième" })
            await CreateItemAsync(owner, categoryId, title: title, shopId: shop);

        var first = await GetShopItemsAsync(owner, shop, "?page=1&pageSize=2");
        var second = await GetShopItemsAsync(owner, shop, "?page=2&pageSize=2");

        Assert.Equal(3, first.TotalCount);
        Assert.Equal(["Troisième", "Deuxième"], first.Items.Select(i => i.Title));
        Assert.Equal(["Premier"], second.Items.Select(i => i.Title));
    }

    [Fact]
    public async Task ListItems_ByAnotherUser_Returns403()
    {
        var owner = await RegisterUserAsync("alice");
        var intruder = await RegisterUserAsync("mallory");
        var shop = await CreateShopAsync(owner);
        await CreateItemAsync(owner, await CreateCategoryAsync(), shopId: shop);

        var response = await intruder.Client.GetAsync($"/api/shops/{shop}/items");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ListItems_WithoutToken_Returns401_AndUnknownShopReturns404()
    {
        var owner = await RegisterUserAsync();

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await CreateClient().GetAsync($"/api/shops/{Guid.NewGuid()}/items")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await owner.Client.GetAsync($"/api/shops/{Guid.NewGuid()}/items")).StatusCode);
    }

    // ---------- Logo and banner ----------

    [Theory]
    [InlineData("logo")]
    [InlineData("banner")]
    public async Task Upload_AJpeg_Returns200_StoresTheUrl_AndTheFileIsServed(string kind)
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner);

        var url = await UploadImageOkAsync(owner, shop.Id, kind, FakeJpeg());

        Assert.StartsWith("/uploads/", url);
        Assert.EndsWith(".jpg", url);
        Assert.Equal(HttpStatusCode.OK, await FetchAsync(url)); // the file really is reachable
        var stored = await GetOwnedShopAsync(owner, shop.Id);
        Assert.Equal(url, kind == "logo" ? stored.LogoUrl : stored.BannerUrl);
        Assert.Null(kind == "logo" ? stored.BannerUrl : stored.LogoUrl); // the other image is untouched
    }

    [Fact]
    public async Task Upload_ShowsOnThePublicStorefront_ButOnlyTheImageThatWasSent()
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner, "mialy");
        var logoUrl = await UploadImageOkAsync(owner, shop.Id, "logo", FakePng());

        var storefront = (await CreateClient().GetFromJsonAsync<PublicShopDto>("/api/shops/mialy", Json))!;

        Assert.Equal(logoUrl, storefront.LogoUrl);
        Assert.Null(storefront.BannerUrl);
    }

    [Theory]
    [InlineData("logo", "png")]
    [InlineData("logo", "webp")]
    [InlineData("banner", "png")]
    [InlineData("banner", "webp")]
    public async Task Upload_PngAndWebP_AreAccepted_WithTheRightExtension(string kind, string format)
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner);

        var url = await UploadImageOkAsync(owner, shop.Id, kind, format == "png" ? FakePng() : FakeWebP());

        Assert.EndsWith("." + format, url);
    }

    [Theory]
    [InlineData("logo")]
    [InlineData("banner")]
    public async Task Upload_TrustsTheBytesNotTheFileName_SoATextFileCalledJpgIsRefused(string kind)
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner);

        var response = await owner.Client.PostAsync($"/api/shops/{shop.Id}/{kind}",
            Upload("<?php echo 'not an image'; ?>"u8.ToArray(), "evil.jpg"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var stored = await GetOwnedShopAsync(owner, shop.Id);
        Assert.Null(stored.LogoUrl);
        Assert.Null(stored.BannerUrl);
    }

    [Fact]
    public async Task Upload_AGif_IsRefused()
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner);
        var gif = Filled(32, (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a');

        var response = await owner.Client.PostAsync($"/api/shops/{shop.Id}/logo", Upload(gif, "anim.gif"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Upload_AnEmptyFile_IsRefused()
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner);

        var response = await owner.Client.PostAsync($"/api/shops/{shop.Id}/logo", Upload([]));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Upload_TheLogoLimitIsTwoMegabytes_TheBannerLimitIsFive()
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner);
        const int oneMb = 1024 * 1024;

        // Exactly at the limit: accepted
        await UploadImageOkAsync(owner, shop.Id, "logo", FakeJpeg(2 * oneMb));
        await UploadImageOkAsync(owner, shop.Id, "banner", FakeJpeg(5 * oneMb));

        // One byte over: refused (400 from our own check, or 413 if the request size limit fires first)
        var tooBigLogo = await owner.Client.PostAsync($"/api/shops/{shop.Id}/logo", Upload(FakeJpeg(2 * oneMb + 1)));
        var tooBigBanner = await owner.Client.PostAsync($"/api/shops/{shop.Id}/banner", Upload(FakeJpeg(5 * oneMb + 1)));
        Assert.True(tooBigLogo.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge,
            $"logo: {tooBigLogo.StatusCode}");
        Assert.True(tooBigBanner.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge,
            $"banner: {tooBigBanner.StatusCode}");

        // 3 MB is fine for a banner but too big for a logo: the two limits are really different
        Assert.True((await owner.Client.PostAsync($"/api/shops/{shop.Id}/logo", Upload(FakeJpeg(3 * oneMb)))).StatusCode
            is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge);
        await UploadImageOkAsync(owner, shop.Id, "banner", FakeJpeg(3 * oneMb));
    }

    [Theory]
    [InlineData("logo")]
    [InlineData("banner")]
    public async Task Upload_ByAnotherUser_Returns403_AndStoresNothing(string kind)
    {
        var owner = await RegisterUserAsync("alice");
        var intruder = await RegisterUserAsync("mallory");
        var shop = await CreateShopViaApiAsync(owner);

        var response = await intruder.Client.PostAsync($"/api/shops/{shop.Id}/{kind}", Upload(FakeJpeg()));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var stored = await GetOwnedShopAsync(owner, shop.Id);
        Assert.Null(stored.LogoUrl);
        Assert.Null(stored.BannerUrl);
    }

    [Theory]
    [InlineData("logo")]
    [InlineData("banner")]
    public async Task Upload_WithoutToken_Returns401_AndUnknownShopReturns404(string kind)
    {
        var owner = await RegisterUserAsync();

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await CreateClient().PostAsync($"/api/shops/{Guid.NewGuid()}/{kind}", Upload(FakeJpeg()))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await owner.Client.PostAsync($"/api/shops/{Guid.NewGuid()}/{kind}", Upload(FakeJpeg()))).StatusCode);
    }

    [Fact]
    public async Task Upload_ReplacesThePreviousImage_AndRemovesItsFile()
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner);
        var first = await UploadImageOkAsync(owner, shop.Id, "logo", FakeJpeg());

        var second = await UploadImageOkAsync(owner, shop.Id, "logo", FakePng());

        Assert.NotEqual(first, second);
        Assert.Equal(HttpStatusCode.NotFound, await FetchAsync(first));
        Assert.Equal(HttpStatusCode.OK, await FetchAsync(second));
        Assert.Equal(second, (await GetOwnedShopAsync(owner, shop.Id)).LogoUrl);
    }

    [Fact]
    public async Task Upload_TheLogoAndTheBannerAreIndependent()
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner);
        var logo = await UploadImageOkAsync(owner, shop.Id, "logo", FakeJpeg());

        var banner = await UploadImageOkAsync(owner, shop.Id, "banner", FakePng());

        var stored = await GetOwnedShopAsync(owner, shop.Id);
        Assert.Equal(logo, stored.LogoUrl);
        Assert.Equal(banner, stored.BannerUrl);
        Assert.Equal(HttpStatusCode.OK, await FetchAsync(logo)); // uploading the banner did not delete the logo
    }

    [Theory]
    [InlineData("logo")]
    [InlineData("banner")]
    public async Task DeleteImage_Returns204_ClearsTheUrl_AndRemovesTheFile(string kind)
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner);
        var url = await UploadImageOkAsync(owner, shop.Id, kind, FakeJpeg());

        var response = await owner.Client.DeleteAsync($"/api/shops/{shop.Id}/{kind}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var stored = await GetOwnedShopAsync(owner, shop.Id);
        Assert.Null(stored.LogoUrl);
        Assert.Null(stored.BannerUrl);
        Assert.Equal(HttpStatusCode.NotFound, await FetchAsync(url));
    }

    [Fact]
    public async Task DeleteImage_WhenThereIsNone_IsStillA204()
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/shops/{shop.Id}/logo")).StatusCode);
    }

    [Theory]
    [InlineData("logo")]
    [InlineData("banner")]
    public async Task DeleteImage_ByAnotherUser_Returns403_AndKeepsTheImage(string kind)
    {
        var owner = await RegisterUserAsync("alice");
        var intruder = await RegisterUserAsync("mallory");
        var shop = await CreateShopViaApiAsync(owner);
        var url = await UploadImageOkAsync(owner, shop.Id, kind, FakeJpeg());

        var response = await intruder.Client.DeleteAsync($"/api/shops/{shop.Id}/{kind}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await FetchAsync(url));
    }

    [Fact]
    public async Task DeleteShop_AlsoRemovesItsLogoAndBannerFiles()
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner);
        var logo = await UploadImageOkAsync(owner, shop.Id, "logo", FakeJpeg());
        var banner = await UploadImageOkAsync(owner, shop.Id, "banner", FakePng());

        var response = await owner.Client.DeleteAsync($"/api/shops/{shop.Id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, await FetchAsync(logo));
        Assert.Equal(HttpStatusCode.NotFound, await FetchAsync(banner));
    }

    [Fact]
    public async Task UpdatingTheShopTexts_DoesNotTouchItsImages()
    {
        var owner = await RegisterUserAsync();
        var shop = await CreateShopViaApiAsync(owner, "mialy");
        var logo = await UploadImageOkAsync(owner, shop.Id, "logo", FakeJpeg());

        await owner.Client.PutAsJsonAsync($"/api/shops/{shop.Id}", NewUpdate(slug: "mialy"), Json);

        Assert.Equal(logo, (await GetOwnedShopAsync(owner, shop.Id)).LogoUrl);
    }

    // ---------- Acceptance flows (the API only, no arranging in the database) ----------

    [Fact]
    public async Task ANewUser_CreatesAShop_ThenPublishesAnItem_ThatShowsOnTheStorefrontAndInTheCatalogue()
    {
        var user = await RegisterUserAsync("mialy");
        var categoryId = await CreateCategoryAsync();

        var shop = await CreateShopViaApiAsync(user, "mialy");
        var item = await CreateItemAsync(user, categoryId, shopId: shop.Id);

        var storefront = (await CreateClient().GetFromJsonAsync<PublicShopDto>("/api/shops/mialy", Json))!;
        var inShop = await SearchItemsAsync($"?shopId={storefront.Id}");
        var inCatalogue = await SearchItemsAsync();
        Assert.Equal(1, storefront.AvailableItemsCount);
        Assert.Equal(item.Id, Assert.Single(inShop.Items).Id);
        Assert.Equal("mialy", Assert.Single(inShop.Items).Shop.Slug);
        Assert.Equal(item.Id, Assert.Single(inCatalogue.Items).Id);
    }

    [Fact]
    public async Task UseMyName_CreatesAShopNamedAfterTheUserName_AndProposesASuffixWhenTheSlugIsTaken()
    {
        // The front fills the form from the user name: name = user name, slug = that name made URL-safe
        var first = await RegisterUserAsync("Mialy");
        var slug = ShopSlug.FromName(first.UserName);
        Assert.Equal("mialy", slug);
        Assert.True((await CheckSlugAsync(slug)).Available);

        var created = await PostShopAsync(first, NewShop(slug, first.UserName));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var shop = (await created.Content.ReadFromJsonAsync<ShopDto>(Json))!;
        Assert.Equal("Mialy", shop.Name);
        Assert.Equal("mialy", shop.Slug);

        // Another user whose user name gives the same slug: the form is offered "-2"
        var second = await RegisterUserAsync("mialy_");
        var check = await CheckSlugAsync(ShopSlug.FromName(second.UserName));
        Assert.False(check.Available);
        Assert.Equal(SlugProblem.Taken, check.Reason);
        Assert.Equal("mialy-2", check.Suggestion);

        var secondCreated = await PostShopAsync(second, NewShop(check.Suggestion!, second.UserName));
        Assert.Equal(HttpStatusCode.Created, secondCreated.StatusCode);
        Assert.Equal("mialy-2", (await secondCreated.Content.ReadFromJsonAsync<ShopDto>(Json))!.Slug);
    }

    [Fact]
    public async Task Seed_GivesAliceAndBobAShopEach_WithTheirDemoItems()
    {
        using (var scope = Fixture.Factory.Services.CreateScope())
        {
            await SeedData.SeedAsync(
                scope.ServiceProvider.GetRequiredService<AppDbContext>(),
                scope.ServiceProvider.GetRequiredService<UserManager<JP.Api.Entities.User>>());
        }

        var shops = await WithDbAsync(db => db.Shops.AsNoTracking().Include(s => s.Owner).Include(s => s.Items).ToListAsync());

        Assert.Equal(["alice", "bob"], shops.Select(s => s.Slug).Order());
        Assert.Single(shops.Single(s => s.Slug == "alice").Items);
        Assert.Equal(2, shops.Single(s => s.Slug == "bob").Items.Count);
        Assert.All(shops.SelectMany(s => s.Items), item => Assert.Equal(item.SellerId, shops.Single(s => s.Id == item.ShopId).OwnerId));
    }
}

