using System.Net;
using System.Net.Http.Json;
using JP.Api.Dtos;
using JP.Api.Entities;
using JP.Api.IntegrationTests.Infrastructure;

namespace JP.Api.IntegrationTests;

/// <summary>
/// The negotiation: the buyer proposes, the seller (or later the buyer) answers with another price.
/// Each proposal is its own offer; the one on the table is the only Pending one.
/// </summary>
public class CounterOffersTests(IntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    private static Task<HttpResponseMessage> CounterAsync(TestUser user, Guid offerId, decimal amount) =>
        user.Client.PostAsJsonAsync($"/api/offers/{offerId}/counter", new CounterOfferRequest(amount), Json);

    private static Task<HttpResponseMessage> AnswerAsync(TestUser user, Guid offerId, string action) =>
        user.Client.PostAsync($"/api/offers/{offerId}/{action}", null);

    private static async Task<OfferDto> ReadOfferAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<OfferDto>(Json))!;

    private static async Task<List<OfferDto>> HistoryAsync(TestUser seller, Guid itemId)
    {
        var page = (await (await seller.Client.GetAsync($"/api/items/{itemId}/offers?pageSize=50"))
            .Content.ReadFromJsonAsync<PagedResult<OfferDto>>(Json))!;
        return page.Items.OrderBy(o => o.CreatedAt).ToList();
    }

    /// <summary>A 50 € item, and a 30 € offer from the buyer (Pending, proposed by the buyer).</summary>
    private async Task<(TestUser Seller, TestUser Buyer, ItemDetailDto Item, OfferDto Offer)> ArrangeAsync()
    {
        var seller = await RegisterUserAsync("alice");
        var buyer = await RegisterUserAsync("bob");
        var item = await CreateItemAsync(seller, await CreateCategoryAsync(), price: 50m);
        var offer = await MakeOfferAsync(buyer, item.Id, 30m);
        return (seller, buyer, item, offer);
    }

    // ---------- The seller counters ----------

    [Fact]
    public async Task Counter_BySeller_CreatesANewPendingOffer_AndMarksTheOldOneCountered()
    {
        var (seller, buyer, item, offer) = await ArrangeAsync();

        var response = await CounterAsync(seller, offer.Id, 45m);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var counter = await ReadOfferAsync(response);
        Assert.Equal(OfferStatus.Pending, counter.Status);
        Assert.Equal(OfferParty.Seller, counter.ProposedBy);
        Assert.Equal(45m, counter.Amount);
        Assert.Equal(buyer.Id, counter.BuyerId); // the buyer of the negotiation does not change
        Assert.Null(counter.RespondedAt);

        var history = await HistoryAsync(seller, item.Id);
        Assert.Equal([OfferStatus.Countered, OfferStatus.Pending], history.Select(o => o.Status));
        Assert.NotNull(history[0].RespondedAt);
        Assert.Equal(OfferParty.Buyer, history[0].ProposedBy);
        // Nothing is reserved yet: the buyer has to answer
        Assert.Equal(ItemStatus.Available, await GetItemStatusAsync(item.Id));
    }

    [Fact]
    public async Task Counter_ShowsUpInTheBuyersOffers_ProposedByTheSeller()
    {
        var (seller, buyer, _, offer) = await ArrangeAsync();
        await CounterAsync(seller, offer.Id, 45m);

        var mine = (await (await buyer.Client.GetAsync("/api/users/me/offers"))
            .Content.ReadFromJsonAsync<PagedResult<OfferDto>>(Json))!;

        var waiting = Assert.Single(mine.Items, o => o.Status == OfferStatus.Pending);
        Assert.Equal(OfferParty.Seller, waiting.ProposedBy);
        Assert.Equal(45m, waiting.Amount);
    }

    [Fact]
    public async Task Counter_AcceptedByTheBuyer_ReservesTheItemAtTheCounterPrice()
    {
        var (seller, buyer, item, offer) = await ArrangeAsync();
        var counter = await ReadOfferAsync(await CounterAsync(seller, offer.Id, 45m));

        var response = await AnswerAsync(buyer, counter.Id, "accept");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var accepted = await ReadOfferAsync(response);
        Assert.Equal(OfferStatus.Accepted, accepted.Status);
        Assert.Equal(45m, accepted.Amount);
        Assert.Equal(ItemStatus.Reserved, await GetItemStatusAsync(item.Id));
    }

    [Fact]
    public async Task Counter_DeclinedByTheBuyer_EndsTheNegotiation()
    {
        var (seller, buyer, item, offer) = await ArrangeAsync();
        var counter = await ReadOfferAsync(await CounterAsync(seller, offer.Id, 45m));

        var response = await AnswerAsync(buyer, counter.Id, "decline");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(OfferStatus.Declined, (await ReadOfferAsync(response)).Status);
        Assert.Equal(ItemStatus.Available, await GetItemStatusAsync(item.Id));
        // The buyer is free to start again
        Assert.Equal(HttpStatusCode.Created, (await buyer.Client.PostAsJsonAsync(
            $"/api/items/{item.Id}/offers", new CreateOfferRequest(35m), Json)).StatusCode);
    }

    // ---------- The whole back and forth ----------

    [Fact]
    public async Task Negotiation_BackAndForth_EndsWithTheLastPriceAccepted()
    {
        var (seller, buyer, item, offer) = await ArrangeAsync();                              // buyer 30
        var s1 = await ReadOfferAsync(await CounterAsync(seller, offer.Id, 45m));            // seller 45
        var b2 = await ReadOfferAsync(await CounterAsync(buyer, s1.Id, 38m));                // buyer 38
        var s2 = await ReadOfferAsync(await CounterAsync(seller, b2.Id, 42m));               // seller 42

        var accepted = await ReadOfferAsync(await AnswerAsync(buyer, s2.Id, "accept"));

        Assert.Equal(42m, accepted.Amount);
        var history = await HistoryAsync(seller, item.Id);
        Assert.Equal([30m, 45m, 38m, 42m], history.Select(o => o.Amount));
        Assert.Equal(
            [OfferStatus.Countered, OfferStatus.Countered, OfferStatus.Countered, OfferStatus.Accepted],
            history.Select(o => o.Status));
        Assert.Equal(
            [OfferParty.Buyer, OfferParty.Seller, OfferParty.Buyer, OfferParty.Seller],
            history.Select(o => o.ProposedBy));
        Assert.Equal(ItemStatus.Reserved, await GetItemStatusAsync(item.Id));
    }

    // ---------- Whose turn it is ----------

    [Fact]
    public async Task Counter_ByTheOneWhoProposedThePrice_Returns403()
    {
        var (seller, buyer, item, offer) = await ArrangeAsync();

        var byBuyerOnTheirOwnOffer = await CounterAsync(buyer, offer.Id, 20m);
        var counter = await ReadOfferAsync(await CounterAsync(seller, offer.Id, 45m));
        var bySellerOnTheirOwnCounter = await CounterAsync(seller, counter.Id, 46m);

        Assert.Equal(HttpStatusCode.Forbidden, byBuyerOnTheirOwnOffer.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, bySellerOnTheirOwnCounter.StatusCode);
        Assert.Equal(2, (await HistoryAsync(seller, item.Id)).Count); // nothing was added by the refusals
    }

    [Fact]
    public async Task Counter_AndAnswers_ByAStranger_Return403()
    {
        var (seller, _, item, offer) = await ArrangeAsync();
        var stranger = await RegisterUserAsync("mallory");
        var counter = await ReadOfferAsync(await CounterAsync(seller, offer.Id, 45m));

        Assert.Equal(HttpStatusCode.Forbidden, (await CounterAsync(stranger, counter.Id, 40m)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await AnswerAsync(stranger, counter.Id, "accept")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await AnswerAsync(stranger, counter.Id, "decline")).StatusCode);
        Assert.Equal(ItemStatus.Available, await GetItemStatusAsync(item.Id));
    }

    [Fact]
    public async Task Accept_ASellersCounterOffer_BySellerHimself_Returns403()
    {
        var (seller, _, item, offer) = await ArrangeAsync();
        var counter = await ReadOfferAsync(await CounterAsync(seller, offer.Id, 45m));

        var response = await AnswerAsync(seller, counter.Id, "accept");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(ItemStatus.Available, await GetItemStatusAsync(item.Id));
    }

    // ---------- The prices must converge ----------

    [Theory]
    [InlineData(30)]   // the buyer's own price: nothing to negotiate, accept instead
    [InlineData(20)]   // below it: the seller would be going the wrong way
    [InlineData(50)]   // the asking price: that is "Réserver", not a counter-offer
    [InlineData(60)]
    public async Task Counter_BySeller_OutsideBuyerPriceAndAskingPrice_Returns400(decimal amount)
    {
        var (seller, _, item, offer) = await ArrangeAsync();

        var response = await CounterAsync(seller, offer.Id, amount);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Single(await HistoryAsync(seller, item.Id));
        Assert.Equal(OfferStatus.Pending, (await HistoryAsync(seller, item.Id))[0].Status);
    }

    [Theory]
    [InlineData(45)]   // the seller's price: accept instead
    [InlineData(48)]   // above it: the buyer would be going the wrong way
    public async Task Counter_ByBuyer_AtOrAboveTheSellersPrice_Returns400(decimal amount)
    {
        var (seller, buyer, _, offer) = await ArrangeAsync();
        var counter = await ReadOfferAsync(await CounterAsync(seller, offer.Id, 45m));

        var response = await CounterAsync(buyer, counter.Id, amount);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task Counter_WithANonPositiveAmount_Returns400(decimal amount)
    {
        var (seller, _, _, offer) = await ArrangeAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await CounterAsync(seller, offer.Id, amount)).StatusCode);
    }

    // ---------- When it is too late ----------

    [Fact]
    public async Task Counter_OfAnOfferAlreadyAnswered_Returns409()
    {
        var (seller, _, _, offer) = await ArrangeAsync();
        await CounterAsync(seller, offer.Id, 45m);

        var again = await CounterAsync(seller, offer.Id, 46m);

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Counter_WhenTheItemIsNoLongerAvailable_Returns409()
    {
        var (seller, _, item, offer) = await ArrangeAsync();
        await SetItemStatusAsync(item.Id, ItemStatus.Reserved);

        var response = await CounterAsync(seller, offer.Id, 45m);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Counter_InAPausedShop_Returns409_ButAcceptingStillWorks()
    {
        var (seller, buyer, item, offer) = await ArrangeAsync();
        var counter = await ReadOfferAsync(await CounterAsync(seller, offer.Id, 45m));
        await WithDbAsync(async db =>
        {
            db.Shops.Single(s => s.Slug == item.Shop.Slug).Status = ShopStatus.Paused;
            await db.SaveChangesAsync();
        });

        var newProposal = await CounterAsync(buyer, counter.Id, 40m);
        var accept = await AnswerAsync(buyer, counter.Id, "accept"); // a sale already in progress carries on

        Assert.Equal(HttpStatusCode.Conflict, newProposal.StatusCode);
        Assert.Equal(HttpStatusCode.OK, accept.StatusCode);
    }

    [Fact]
    public async Task Counter_OfUnknownOffer_Returns404_AndWithoutTokenReturns401()
    {
        var user = await RegisterUserAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await CounterAsync(user, Guid.NewGuid(), 10m)).StatusCode);
        var anonymous = await CreateClient().PostAsJsonAsync(
            $"/api/offers/{Guid.NewGuid()}/counter", new CounterOfferRequest(10m), Json);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task Offer_WhileACounterOfferIsWaiting_Returns409()
    {
        var (seller, buyer, item, offer) = await ArrangeAsync();
        await CounterAsync(seller, offer.Id, 45m);

        // One proposal on the table per buyer: answer it first
        var response = await buyer.Client.PostAsJsonAsync(
            $"/api/items/{item.Id}/offers", new CreateOfferRequest(35m), Json);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    // ---------- Races and limits ----------

    [Fact]
    public async Task AcceptAndCounter_AtTheSameTime_OnlyOneWins()
    {
        var (seller, _, item, offer) = await ArrangeAsync();

        var responses = await Task.WhenAll(AnswerAsync(seller, offer.Id, "accept"), CounterAsync(seller, offer.Id, 45m));

        Assert.Equal(1, responses.Count(r => r.IsSuccessStatusCode));
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        var history = await HistoryAsync(seller, item.Id);
        // Either the offer was accepted (item reserved, no counter) or countered (item available, one pending)
        var reserved = await GetItemStatusAsync(item.Id) == ItemStatus.Reserved;
        Assert.Equal(reserved ? 1 : 2, history.Count);
        Assert.Equal(reserved ? 0 : 1, history.Count(o => o.Status == OfferStatus.Pending));
    }

    [Fact]
    public async Task Accept_ACounterOffer_ByABuyerWhoHoldsTheMaximum_Returns409_AndNothingChanges()
    {
        var (seller, buyer, item, offer) = await ArrangeAsync();
        var counter = await ReadOfferAsync(await CounterAsync(seller, offer.Id, 45m));
        var category = await CreateCategoryAsync("Pulls");
        for (var i = 0; i < 3; i++)
            (await buyer.Client.PostAsync($"/api/items/{(await CreateItemAsync(seller, category)).Id}/reserve", null))
                .EnsureSuccessStatusCode();

        var response = await AnswerAsync(buyer, counter.Id, "accept");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ItemStatus.Available, await GetItemStatusAsync(item.Id));
        Assert.Equal(OfferStatus.Pending, (await HistoryAsync(seller, item.Id)).Last().Status);
    }
}
