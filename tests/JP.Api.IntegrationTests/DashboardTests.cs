using System.Net;
using System.Net.Http.Json;
using JP.Api.Dtos;
using JP.Api.Entities;
using JP.Api.IntegrationTests.Infrastructure;

namespace JP.Api.IntegrationTests;

/// <summary>The lists behind the seller's dashboard and the buyer's purchases.</summary>
public class DashboardTests(IntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    private static async Task<PagedResult<T>> GetPageAsync<T>(TestUser user, string url)
    {
        var response = await user.Client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PagedResult<T>>(Json))!;
    }

    private static Task<HttpResponseMessage> ReserveAsync(TestUser buyer, Guid itemId) =>
        buyer.Client.PostAsync($"/api/items/{itemId}/reserve", null);

    private static Task<HttpResponseMessage> CounterAsync(TestUser user, Guid offerId, decimal amount) =>
        user.Client.PostAsJsonAsync($"/api/offers/{offerId}/counter", new CounterOfferRequest(amount), Json);

    // ---------- Received offers ----------

    [Fact]
    public async Task ReceivedOffers_ListsTheOffersOnEveryItemOfTheSeller_AndOnlyTheirs()
    {
        var alice = await RegisterUserAsync("alice");
        var bob = await RegisterUserAsync("bob");
        var carol = await RegisterUserAsync("carol");
        var category = await CreateCategoryAsync();
        var firstShop = await CreateShopAsync(alice);
        var secondShop = await CreateShopAsync(alice);
        var onFirst = await CreateItemAsync(alice, category, price: 50m, shopId: firstShop);
        var onSecond = await CreateItemAsync(alice, category, price: 60m, shopId: secondShop);
        var notAlices = await CreateItemAsync(carol, category, price: 70m);
        await MakeOfferAsync(bob, onFirst.Id, 30m);
        await MakeOfferAsync(bob, onSecond.Id, 40m);
        await MakeOfferAsync(bob, notAlices.Id, 50m);

        var received = await GetPageAsync<OfferDto>(alice, "/api/users/me/received-offers");

        Assert.Equal(2, received.TotalCount);
        // Same two items, whatever the order: the ids are random Guids, so sort both sides the same way
        Assert.Equal(new[] { onFirst.Id, onSecond.Id }.Order(), received.Items.Select(o => o.ItemId).Order());
        var offer = received.Items.Single(o => o.ItemId == onFirst.Id);
        Assert.Equal("bob", offer.BuyerUserName);
        Assert.Equal("alice", offer.SellerUserName);
        Assert.Equal(alice.Id, offer.SellerId);
        Assert.Equal(ItemStatus.Available, offer.ItemStatus);
        Assert.Equal(50m, offer.ItemPrice);
    }

    [Fact]
    public async Task ReceivedOffers_PutsTheOnesWaitingForMyAnswerFirst_ThenNewestFirst()
    {
        var alice = await RegisterUserAsync("alice");
        var bob = await RegisterUserAsync("bob");
        var carol = await RegisterUserAsync("carol");
        var dave = await RegisterUserAsync("dave");
        var category = await CreateCategoryAsync();
        var first = await CreateItemAsync(alice, category, price: 50m, title: "Premier");
        var second = await CreateItemAsync(alice, category, price: 50m, title: "Deuxième");
        var third = await CreateItemAsync(alice, category, price: 50m, title: "Troisième");
        var declined = await MakeOfferAsync(bob, first.Id, 20m);          // oldest, but already answered
        await seller_Decline(alice, declined.Id);
        var counteredFrom = await MakeOfferAsync(carol, second.Id, 30m);   // answered with a counter-offer
        await CounterAsync(alice, counteredFrom.Id, 40m);                  // now waiting for CAROL, not for alice
        var needsAnswer = await MakeOfferAsync(dave, third.Id, 35m);       // newest and waiting for alice

        var received = await GetPageAsync<OfferDto>(alice, "/api/users/me/received-offers");

        // The only offer alice must answer comes first, whatever its date; the rest is newest first
        Assert.Equal(needsAnswer.Id, received.Items[0].Id);
        var rest = received.Items.Skip(1).ToList();
        Assert.Equal(rest.OrderByDescending(o => o.CreatedAt).Select(o => o.Id), rest.Select(o => o.Id));
        Assert.Equal(4, received.TotalCount);
    }

    private static Task seller_Decline(TestUser seller, Guid offerId) =>
        seller.Client.PostAsync($"/api/offers/{offerId}/decline", null);

    [Fact]
    public async Task ReceivedOffers_CanBeFilteredByStatus()
    {
        var alice = await RegisterUserAsync("alice");
        var bob = await RegisterUserAsync("bob");
        var category = await CreateCategoryAsync();
        var one = await CreateItemAsync(alice, category, price: 50m);
        var two = await CreateItemAsync(alice, category, price: 50m);
        var declined = await MakeOfferAsync(bob, one.Id, 20m);
        await seller_Decline(alice, declined.Id);
        await MakeOfferAsync(bob, two.Id, 30m);

        var pending = await GetPageAsync<OfferDto>(alice, "/api/users/me/received-offers?status=Pending");
        var refused = await GetPageAsync<OfferDto>(alice, "/api/users/me/received-offers?status=Declined");

        Assert.Equal(OfferStatus.Pending, Assert.Single(pending.Items).Status);
        Assert.Equal(OfferStatus.Declined, Assert.Single(refused.Items).Status);
    }

    [Fact]
    public async Task ReceivedOffers_WithABadStatus_Returns400_AndWithoutTokenReturns401()
    {
        var alice = await RegisterUserAsync("alice");

        Assert.Equal(HttpStatusCode.BadRequest, (await alice.Client.GetAsync("/api/users/me/received-offers?status=Nope")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await CreateClient().GetAsync("/api/users/me/received-offers")).StatusCode);
    }

    [Fact]
    public async Task MyOffers_PutsTheSellersCounterOffersWaitingForMeFirst()
    {
        var alice = await RegisterUserAsync("alice");
        var bob = await RegisterUserAsync("bob");
        var category = await CreateCategoryAsync();
        var old = await CreateItemAsync(alice, category, price: 50m);
        var recent = await CreateItemAsync(alice, category, price: 50m);
        var counteredOffer = await MakeOfferAsync(bob, old.Id, 20m);
        var plainOffer = await MakeOfferAsync(bob, recent.Id, 25m);
        var counter = (await (await CounterAsync(alice, counteredOffer.Id, 40m)).Content.ReadFromJsonAsync<OfferDto>(Json))!;

        var mine = await GetPageAsync<OfferDto>(bob, "/api/users/me/offers");

        // The counter-offer bob has to answer beats his newer, still unanswered offer
        Assert.Equal(counter.Id, mine.Items[0].Id);
        Assert.Equal(plainOffer.Id, mine.Items[1].Id);
    }

    // ---------- Reservations, as the seller ----------

    [Fact]
    public async Task Reservations_AsSeller_ShowTheBuyer_ThePrice_AndWhenItEnds()
    {
        var alice = await RegisterUserAsync("alice");
        var bob = await RegisterUserAsync("bob");
        var item = await CreateItemAsync(alice, await CreateCategoryAsync(), price: 50m);
        var offer = (await (await ReserveAsync(bob, item.Id)).Content.ReadFromJsonAsync<OfferDto>(Json))!;

        var list = await GetPageAsync<ReservationDto>(alice, "/api/users/me/reservations?role=Seller");

        var row = Assert.Single(list.Items);
        Assert.Equal(item.Id, row.ItemId);
        Assert.Equal(ItemStatus.Reserved, row.ItemStatus);
        Assert.Equal(offer.Id, row.OfferId);
        Assert.Equal(50m, row.AgreedPrice);
        Assert.Equal(bob.Id, row.OtherPartyId);
        Assert.Equal("bob", row.OtherPartyUserName);
        Assert.Equal(offer.RespondedAt, row.ReservedAt);
        Assert.Equal(offer.RespondedAt!.Value.AddHours(48), row.ExpiresAt);
        Assert.Null(row.SoldAt);
    }

    [Fact]
    public async Task Reservations_AsSeller_CarryTheNegotiatedPrice_NotTheAskingPrice()
    {
        var alice = await RegisterUserAsync("alice");
        var bob = await RegisterUserAsync("bob");
        var (item, _) = await CreateReservedItemAsync(alice, bob, await CreateCategoryAsync(), price: 50m, offerAmount: 42m);

        var row = Assert.Single((await GetPageAsync<ReservationDto>(alice, "/api/users/me/reservations?role=Seller")).Items);

        Assert.Equal(item.Id, row.ItemId);
        Assert.Equal(42m, row.AgreedPrice);
        Assert.Equal(50m, row.ItemPrice);
    }

    [Fact]
    public async Task Reservations_AsSeller_ListSoldItems_IncludingOnesSoldElsewhere_AndNeverAvailableOnes()
    {
        var alice = await RegisterUserAsync("alice");
        var bob = await RegisterUserAsync("bob");
        var category = await CreateCategoryAsync();
        var soldHere = await CreateItemAsync(alice, category, title: "Vendu ici");
        var soldElsewhere = await CreateItemAsync(alice, category, title: "Vendu ailleurs");
        await CreateItemAsync(alice, category, title: "Toujours en vente");
        (await ReserveAsync(bob, soldHere.Id)).EnsureSuccessStatusCode();
        (await alice.Client.PostAsync($"/api/items/{soldHere.Id}/mark-sold", null)).EnsureSuccessStatusCode();
        (await alice.Client.PostAsync($"/api/items/{soldElsewhere.Id}/mark-sold", null)).EnsureSuccessStatusCode();

        var sold = await GetPageAsync<ReservationDto>(alice, "/api/users/me/reservations?role=Seller&status=Sold");

        Assert.Equal(2, sold.TotalCount);
        Assert.All(sold.Items, r => { Assert.Equal(ItemStatus.Sold, r.ItemStatus); Assert.NotNull(r.SoldAt); Assert.Null(r.ExpiresAt); });
        var here = sold.Items.Single(r => r.ItemId == soldHere.Id);
        Assert.Equal("bob", here.OtherPartyUserName);
        Assert.NotNull(here.AgreedPrice);
        var elsewhere = sold.Items.Single(r => r.ItemId == soldElsewhere.Id);
        Assert.Null(elsewhere.OfferId);
        Assert.Null(elsewhere.AgreedPrice);
        Assert.Null(elsewhere.OtherPartyId);
        Assert.Null(elsewhere.ReservedAt);
    }

    [Fact]
    public async Task Reservations_ListReservedFirst_TheOneEndingSoonestOnTop_ThenSoldNewestFirst()
    {
        var alice = await RegisterUserAsync("alice");
        var bob = await RegisterUserAsync("bob");
        var carol = await RegisterUserAsync("carol");
        var category = await CreateCategoryAsync();
        var sold = await CreateItemAsync(alice, category, title: "Vendu");
        var older = await CreateItemAsync(alice, category, title: "Réservé en premier");
        var newer = await CreateItemAsync(alice, category, title: "Réservé ensuite");
        (await ReserveAsync(bob, sold.Id)).EnsureSuccessStatusCode();
        (await alice.Client.PostAsync($"/api/items/{sold.Id}/mark-sold", null)).EnsureSuccessStatusCode();
        (await ReserveAsync(carol, older.Id)).EnsureSuccessStatusCode();
        (await ReserveAsync(bob, newer.Id)).EnsureSuccessStatusCode();

        var list = await GetPageAsync<ReservationDto>(alice, "/api/users/me/reservations?role=Seller");

        Assert.Equal([older.Id, newer.Id, sold.Id], list.Items.Select(r => r.ItemId));
    }

    [Fact]
    public async Task Reservations_AsSeller_NeverShowAnotherSellersItems()
    {
        var alice = await RegisterUserAsync("alice");
        var bob = await RegisterUserAsync("bob");
        var carol = await RegisterUserAsync("carol");
        var item = await CreateItemAsync(carol, await CreateCategoryAsync());
        (await ReserveAsync(bob, item.Id)).EnsureSuccessStatusCode();

        var list = await GetPageAsync<ReservationDto>(alice, "/api/users/me/reservations?role=Seller");

        Assert.Empty(list.Items);
        Assert.Equal(0, list.TotalCount);
    }

    // ---------- Reservations, as the buyer ----------

    [Fact]
    public async Task Reservations_AsBuyer_ShowMyItems_WithTheSeller_AndTheTimeLeft()
    {
        var alice = await RegisterUserAsync("alice");
        var bob = await RegisterUserAsync("bob");
        var carol = await RegisterUserAsync("carol");
        var category = await CreateCategoryAsync();
        var (mine, offer) = await CreateReservedItemAsync(alice, bob, category, price: 50m, offerAmount: 42m);
        var someoneElses = await CreateItemAsync(alice, category);
        (await ReserveAsync(carol, someoneElses.Id)).EnsureSuccessStatusCode();

        var list = await GetPageAsync<ReservationDto>(bob, "/api/users/me/reservations?role=Buyer");

        var row = Assert.Single(list.Items);
        Assert.Equal(mine.Id, row.ItemId);
        Assert.Equal(42m, row.AgreedPrice);
        Assert.Equal(alice.Id, row.OtherPartyId);
        Assert.Equal("alice", row.OtherPartyUserName);
        Assert.Equal(offer.RespondedAt!.Value.AddHours(48), row.ExpiresAt);
    }

    [Fact]
    public async Task Reservations_AsBuyer_DropACancelledReservation_AndKeepABoughtItem()
    {
        var alice = await RegisterUserAsync("alice");
        var bob = await RegisterUserAsync("bob");
        var category = await CreateCategoryAsync();
        var cancelled = await CreateItemAsync(alice, category, title: "Annulé");
        var bought = await CreateItemAsync(alice, category, title: "Acheté");
        (await ReserveAsync(bob, cancelled.Id)).EnsureSuccessStatusCode();
        (await bob.Client.PostAsync($"/api/items/{cancelled.Id}/cancel-reservation", null)).EnsureSuccessStatusCode();
        (await ReserveAsync(bob, bought.Id)).EnsureSuccessStatusCode();
        (await alice.Client.PostAsync($"/api/items/{bought.Id}/mark-sold", null)).EnsureSuccessStatusCode();

        var list = await GetPageAsync<ReservationDto>(bob, "/api/users/me/reservations?role=Buyer");

        var row = Assert.Single(list.Items);
        Assert.Equal(bought.Id, row.ItemId);
        Assert.Equal(ItemStatus.Sold, row.ItemStatus);
    }

    // ---------- Rules of the endpoint ----------

    [Fact]
    public async Task Reservations_WithoutARole_Returns400_AndWithoutTokenReturns401()
    {
        var user = await RegisterUserAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await user.Client.GetAsync("/api/users/me/reservations")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await user.Client.GetAsync("/api/users/me/reservations?role=Admin")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await user.Client.GetAsync("/api/users/me/reservations?role=Seller&status=Available")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await CreateClient().GetAsync("/api/users/me/reservations?role=Seller")).StatusCode);
    }

    [Fact]
    public async Task Reservations_ArePaginated()
    {
        var alice = await RegisterUserAsync("alice");
        var bob = await RegisterUserAsync("bob");
        var category = await CreateCategoryAsync();
        for (var i = 0; i < 3; i++)
            (await ReserveAsync(bob, (await CreateItemAsync(alice, category, title: $"Robe {i}")).Id)).EnsureSuccessStatusCode();

        var second = await GetPageAsync<ReservationDto>(alice, "/api/users/me/reservations?role=Seller&page=2&pageSize=2");

        Assert.Equal(3, second.TotalCount);
        Assert.Single(second.Items);
    }
}
