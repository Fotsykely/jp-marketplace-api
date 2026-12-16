using System.Net;
using System.Net.Http.Json;
using JP.Api.Dtos;
using JP.Api.Entities;
using JP.Api.IntegrationTests.Infrastructure;

namespace JP.Api.IntegrationTests;

/// <summary>
/// Phone numbers: given once on the account, needed to reserve or negotiate, and shown only to the
/// other person of an active reservation.
/// </summary>
public class ContactTests(IntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    private static Task<HttpResponseMessage> PutContactAsync(TestUser user, string? phone, bool isWhatsApp = true) =>
        user.Client.PutAsJsonAsync("/api/users/me/contact", new { phoneNumber = phone, isWhatsApp }, Json);

    private static Task<HttpResponseMessage> ReserveAsync(TestUser buyer, Guid itemId) =>
        buyer.Client.PostAsync($"/api/items/{itemId}/reserve", null);

    private static async Task<ContactDto> ReadContactAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ContactDto>(Json))!;

    // ---------- My number ----------

    [Fact]
    public async Task UpdateContact_SavesTheNumber_AndMeReturnsIt()
    {
        var user = await RegisterUserAsync("alice", withPhone: false);

        var response = await PutContactAsync(user, "  034 12 345 67 ", isWhatsApp: false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var me = (await (await user.Client.GetAsync("/api/auth/me")).Content.ReadFromJsonAsync<UserDto>(Json))!;
        Assert.Equal("034 12 345 67", me.PhoneNumber); // trimmed, as typed
        Assert.False(me.PhoneIsWhatsApp);
    }

    [Fact]
    public async Task Register_StartsWithoutANumber_AndWhatsAppTicked()
    {
        var user = await RegisterUserAsync("alice", withPhone: false);

        var me = (await (await user.Client.GetAsync("/api/auth/me")).Content.ReadFromJsonAsync<UserDto>(Json))!;

        Assert.Null(me.PhoneNumber);
        Assert.True(me.PhoneIsWhatsApp);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("12345")]        // fits the pattern but is too short for a phone
    [InlineData("()()()()")]
    [InlineData("+1234567890123456")]
    public async Task UpdateContact_WithAnInvalidNumber_Returns400(string? phone)
    {
        var user = await RegisterUserAsync("alice", withPhone: false);

        var response = await PutContactAsync(user, phone);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var me = (await (await user.Client.GetAsync("/api/auth/me")).Content.ReadFromJsonAsync<UserDto>(Json))!;
        Assert.Null(me.PhoneNumber);
    }

    [Fact]
    public async Task UpdateContact_WithoutToken_Returns401()
    {
        var response = await CreateClient().PutAsJsonAsync(
            "/api/users/me/contact", new UpdateContactRequest("034 12 345 67"), Json);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ---------- A number is needed to act ----------

    [Fact]
    public async Task WithoutANumber_MakingAnOfferReservingAndAnsweringAreRefused_WithAPhoneRequiredCode()
    {
        var seller = await RegisterUserAsync("alice");
        var buyerWithoutPhone = await RegisterUserAsync("bob", withPhone: false);
        var item = await CreateItemAsync(seller, await CreateCategoryAsync(), price: 50m);

        var offer = await buyerWithoutPhone.Client.PostAsJsonAsync(
            $"/api/items/{item.Id}/offers", new CreateOfferRequest(35m), Json);
        var reserve = await ReserveAsync(buyerWithoutPhone, item.Id);

        Assert.Equal(HttpStatusCode.Conflict, offer.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, reserve.StatusCode);
        Assert.Contains("\"code\":\"phone_required\"", await reserve.Content.ReadAsStringAsync());
        Assert.Equal(ItemStatus.Available, await GetItemStatusAsync(item.Id));
        Assert.Equal(0, await WithDbAsync(db => Task.FromResult(db.Offers.Count())));
    }

    [Fact]
    public async Task WithoutANumber_ASellerCannotAcceptOrCounter_ButCanDecline()
    {
        var seller = await RegisterUserAsync("alice", withPhone: false);
        var buyer = await RegisterUserAsync("bob");
        var item = await CreateItemAsync(seller, await CreateCategoryAsync(), price: 50m);
        var offer = await MakeOfferAsync(buyer, item.Id, 30m);

        var accept = await seller.Client.PostAsync($"/api/offers/{offer.Id}/accept", null);
        var counter = await seller.Client.PostAsJsonAsync(
            $"/api/offers/{offer.Id}/counter", new CounterOfferRequest(40m), Json);
        var decline = await seller.Client.PostAsync($"/api/offers/{offer.Id}/decline", null);

        Assert.Equal(HttpStatusCode.Conflict, accept.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, counter.StatusCode);
        Assert.Contains("phone_required", await accept.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, decline.StatusCode); // a refusal shares no contact
        Assert.Equal(ItemStatus.Available, await GetItemStatusAsync(item.Id));
    }

    [Fact]
    public async Task Reserve_FromASellerWithoutANumber_Returns409_WithAnotherCode()
    {
        // Nobody answers a reservation: the seller's number must already be there
        var seller = await RegisterUserAsync("alice", withPhone: false);
        var buyer = await RegisterUserAsync("bob");
        var item = await CreateItemAsync(seller, await CreateCategoryAsync());

        var response = await ReserveAsync(buyer, item.Id);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("other_phone_missing", await response.Content.ReadAsStringAsync());
        Assert.Equal(ItemStatus.Available, await GetItemStatusAsync(item.Id));
    }

    [Fact]
    public async Task Accept_AnOfferFromABuyerWhoHasNoNumber_Returns409()
    {
        // An offer made before phone numbers existed: the handover could not be arranged
        var seller = await RegisterUserAsync("alice");
        var buyer = await RegisterUserAsync("bob");
        var item = await CreateItemAsync(seller, await CreateCategoryAsync(), price: 50m);
        var offer = await MakeOfferAsync(buyer, item.Id, 30m);
        await WithDbAsync(async db =>
        {
            db.Users.Single(u => u.Id == buyer.Id).PhoneNumber = null;
            await db.SaveChangesAsync();
        });

        var response = await seller.Client.PostAsync($"/api/offers/{offer.Id}/accept", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("other_phone_missing", await response.Content.ReadAsStringAsync());
    }

    // ---------- Seeing the other person's number ----------

    [Fact]
    public async Task Contact_AfterAReservation_EachPartySeesTheOthers_InBothFormats()
    {
        var seller = await RegisterUserAsync("alice");
        var buyer = await RegisterUserAsync("bob", withPhone: false);
        await PutContactAsync(buyer, "+261 33 98 765 43", isWhatsApp: false);
        var item = await CreateItemAsync(seller, await CreateCategoryAsync());
        (await ReserveAsync(buyer, item.Id)).EnsureSuccessStatusCode();

        var seenByBuyer = await ReadContactAsync(await buyer.Client.GetAsync($"/api/items/{item.Id}/contact"));
        var seenBySeller = await ReadContactAsync(await seller.Client.GetAsync($"/api/items/{item.Id}/contact"));

        Assert.Equal(seller.Id, seenByBuyer.UserId);
        Assert.Equal("alice", seenByBuyer.UserName);
        Assert.Equal("034 12 345 67", seenByBuyer.PhoneNumber);
        Assert.Equal("+261341234567", seenByBuyer.PhoneInternational);
        Assert.True(seenByBuyer.IsWhatsApp);
        Assert.Equal(buyer.Id, seenBySeller.UserId);
        Assert.Equal("+261 33 98 765 43", seenBySeller.PhoneNumber);
        Assert.Equal("+261339876543", seenBySeller.PhoneInternational);
        Assert.False(seenBySeller.IsWhatsApp);
    }

    [Fact]
    public async Task Contact_AfterANegotiatedReservation_AlsoWorks()
    {
        var seller = await RegisterUserAsync("alice");
        var buyer = await RegisterUserAsync("bob");
        var (item, _) = await CreateReservedItemAsync(seller, buyer, await CreateCategoryAsync());

        var response = await buyer.Client.GetAsync($"/api/items/{item.Id}/contact");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Contact_ByAStranger_Returns403()
    {
        var seller = await RegisterUserAsync("alice");
        var buyer = await RegisterUserAsync("bob");
        var stranger = await RegisterUserAsync("mallory");
        var (item, _) = await CreateReservedItemAsync(seller, buyer, await CreateCategoryAsync());

        var response = await stranger.Client.GetAsync($"/api/items/{item.Id}/contact");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Contact_IsHiddenAgainOnceTheReservationEnds()
    {
        var seller = await RegisterUserAsync("alice");
        var buyer = await RegisterUserAsync("bob");
        var item = await CreateItemAsync(seller, await CreateCategoryAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await seller.Client.GetAsync($"/api/items/{item.Id}/contact")).StatusCode); // not reserved yet

        (await ReserveAsync(buyer, item.Id)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await seller.Client.GetAsync($"/api/items/{item.Id}/contact")).StatusCode);

        (await buyer.Client.PostAsync($"/api/items/{item.Id}/cancel-reservation", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await seller.Client.GetAsync($"/api/items/{item.Id}/contact")).StatusCode);
        // The cancelled buyer is not "involved" any more
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Client.GetAsync($"/api/items/{item.Id}/contact")).StatusCode);
    }

    [Fact]
    public async Task Contact_OnceSold_Returns409()
    {
        var seller = await RegisterUserAsync("alice");
        var buyer = await RegisterUserAsync("bob");
        var item = await CreateItemAsync(seller, await CreateCategoryAsync());
        (await ReserveAsync(buyer, item.Id)).EnsureSuccessStatusCode();
        (await seller.Client.PostAsync($"/api/items/{item.Id}/mark-sold", null)).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.Conflict, (await seller.Client.GetAsync($"/api/items/{item.Id}/contact")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await buyer.Client.GetAsync($"/api/items/{item.Id}/contact")).StatusCode);
    }

    [Fact]
    public async Task Contact_OfUnknownItem_Returns404_AndWithoutTokenReturns401()
    {
        var user = await RegisterUserAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await user.Client.GetAsync($"/api/items/{Guid.NewGuid()}/contact")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await CreateClient().GetAsync($"/api/items/{Guid.NewGuid()}/contact")).StatusCode);
    }

    // ---------- Privacy ----------

    [Fact]
    public async Task PublicEndpoints_NeverContainAnUsersPhoneNumber()
    {
        var seller = await RegisterUserAsync("alice");
        var buyer = await RegisterUserAsync("bob");
        var item = await CreateItemAsync(seller, await CreateCategoryAsync());
        (await ReserveAsync(buyer, item.Id)).EnsureSuccessStatusCode();
        var anonymous = CreateClient();

        var pages = new[]
        {
            $"/api/items/{item.Id}", "/api/items", $"/api/users/{seller.Id}", $"/api/users/{buyer.Id}",
            $"/api/items/{item.Id}/photos"
        };
        foreach (var url in pages)
        {
            var body = await (await anonymous.GetAsync(url)).Content.ReadAsStringAsync();
            Assert.DoesNotContain("345 67", body);
            Assert.DoesNotContain("261341234567", body);
        }

        // The offers a seller reads about a buyer carry no number either, only the contact endpoint does
        var offers = await (await seller.Client.GetAsync($"/api/items/{item.Id}/offers")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("345 67", offers);
    }
}
