using System.Net;
using System.Net.Http.Json;
using JP.Api.Dtos;
using JP.Api.Entities;
using JP.Api.IntegrationTests.Infrastructure;
using JP.Api.Services;
using JP.Api.Services.Mailing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JP.Api.IntegrationTests;

/// <summary>
/// Offers and reservations tell the person who did NOT act, by e-mail. The mail is stored in the same transaction as
/// the change it reports: a refused action sends nothing, and an unconfirmed address is never written to.
/// </summary>
public class NegotiationNotificationsTests(IntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    private static string Email(TestUser user) => $"{user.UserName}@example.com";

    private Task<List<OutboxEmail>> MailsAsync(EmailKind? kind = null) =>
        WithDbAsync(db => db.OutboxEmails.AsNoTracking()
            .Where(m => kind == null || m.Kind == kind)
            .OrderBy(m => m.CreatedAt).ToListAsync());

    private async Task<OutboxEmail> SingleMailAsync(EmailKind kind, TestUser to)
    {
        var mail = Assert.Single(await MailsAsync(kind));
        Assert.Equal(Email(to), mail.To);
        Assert.Equal(to.Id, mail.UserId);
        return mail;
    }

    private static Task<HttpResponseMessage> AnswerAsync(TestUser user, Guid offerId, string action) =>
        user.Client.PostAsync($"/api/offers/{offerId}/{action}", null);

    private static Task<HttpResponseMessage> CounterAsync(TestUser user, Guid offerId, decimal amount) =>
        user.Client.PostAsJsonAsync($"/api/offers/{offerId}/counter", new CounterOfferRequest(amount), Json);

    private static Task<HttpResponseMessage> PostAsync(TestUser user, string path) => user.Client.PostAsync(path, null);

    private async Task<(TestUser Seller, TestUser Buyer, ItemDetailDto Item)> ArrangeAsync(decimal price = 50m, string title = "Robe fleurie")
    {
        var seller = await RegisterUserAsync("alice");
        var buyer = await RegisterUserAsync("bob");
        var item = await CreateItemAsync(seller, await CreateCategoryAsync(), price, title);
        return (seller, buyer, item);
    }

    private static string Money(decimal amount) => MoneyFormat.Format(amount, "mga");

    // The renderer turns every kind of space of a subject into a plain one (a no-break space in a subject is encoded
    // badly by some mail clients); the body keeps the no-break spaces so a figure never splits across two lines
    private static string InSubject(decimal amount) => Money(amount).Replace('\u00a0', ' ').Replace('\u202f', ' ');

    // ---------- an offer is made ----------

    [Fact]
    public async Task AnOffer_TellsTheSeller_AndOnlyTheSeller()
    {
        var (seller, buyer, item) = await ArrangeAsync();

        await MakeOfferAsync(buyer, item.Id, 40m);

        var mail = await SingleMailAsync(EmailKind.OfferReceived, seller);
        Assert.Equal($"Nouvelle offre de {InSubject(40m)} sur « Robe fleurie »", mail.Subject);
        Assert.Contains("bob", mail.TextBody);
        Assert.Contains(Money(40m), mail.TextBody);
        Assert.Contains(Money(50m), mail.TextBody); // the asking price, to compare
        Assert.Contains("/compte/ventes", mail.TextBody);
        Assert.Single(await MailsAsync()); // nothing to the buyer
    }

    [Fact]
    public async Task AmountsInTheBody_KeepTheirNoBreakSpace_SoAFigureNeverSplitsAcrossTwoLines()
    {
        var (_, buyer, item) = await ArrangeAsync(price: 120_000m);

        await MakeOfferAsync(buyer, item.Id, 85_000m);

        var mail = Assert.Single(await MailsAsync(EmailKind.OfferReceived));
        Assert.Contains("85\u202f000\u00a0Ar", mail.TextBody);
        Assert.Contains("120\u202f000\u00a0Ar", mail.TextBody);
        Assert.Contains("85 000 Ar", mail.Subject); // plain spaces in the subject
    }

    [Fact]
    public async Task ARefusedOffer_SendsNothing()
    {
        var (seller, buyer, item) = await ArrangeAsync();
        await MakeOfferAsync(buyer, item.Id, 40m);
        var before = (await MailsAsync()).Count;

        var ownItem = await seller.Client.PostAsJsonAsync($"/api/items/{item.Id}/offers", new CreateOfferRequest(30m), Json);
        var tooHigh = await (await RegisterUserAsync("carol")).Client.PostAsJsonAsync($"/api/items/{item.Id}/offers", new CreateOfferRequest(50m), Json);
        var again = await buyer.Client.PostAsJsonAsync($"/api/items/{item.Id}/offers", new CreateOfferRequest(45m), Json);

        Assert.All([ownItem, tooHigh, again], r => Assert.False(r.IsSuccessStatusCode));
        Assert.Equal(before, (await MailsAsync()).Count);
    }

    [Fact]
    public async Task ASellerWhoHasNotConfirmedTheirAddress_IsNotWrittenTo_ButTheOfferIsStillMade()
    {
        var (seller, buyer, item) = await ArrangeAsync();
        // Listings from before the confirmation rule exist: their sellers may have an unconfirmed address
        await WithDbAsync(db => db.Users.Where(u => u.Id == seller.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.EmailConfirmed, false)));

        var offer = await MakeOfferAsync(buyer, item.Id, 40m);

        Assert.Equal(OfferStatus.Pending, offer.Status);
        Assert.Empty(await MailsAsync());
    }

    // ---------- the other party answers with another price ----------

    [Fact]
    public async Task ASellersCounterOffer_TellsTheBuyer_AndTheBuyersAnswerTellsTheSeller()
    {
        var (seller, buyer, item) = await ArrangeAsync();
        var offer = await MakeOfferAsync(buyer, item.Id, 30m);

        var counter = (await (await CounterAsync(seller, offer.Id, 45m)).Content.ReadFromJsonAsync<OfferDto>(Json))!;

        var toBuyer = await SingleMailAsync(EmailKind.OfferCountered, buyer);
        Assert.Equal($"alice te propose {InSubject(45m)} pour « Robe fleurie »", toBuyer.Subject);
        Assert.Contains("/compte/offres", toBuyer.TextBody);

        await CounterAsync(buyer, counter.Id, 38m);

        var counters = await MailsAsync(EmailKind.OfferCountered);
        Assert.Equal(2, counters.Count);
        var toSeller = counters[1];
        Assert.Equal(Email(seller), toSeller.To);
        Assert.Equal($"bob te propose {InSubject(38m)} pour « Robe fleurie »", toSeller.Subject);
        Assert.Contains("/compte/ventes", toSeller.TextBody);
    }

    [Fact]
    public async Task ARefusedCounterOffer_SendsNothing()
    {
        var (seller, buyer, item) = await ArrangeAsync();
        var offer = await MakeOfferAsync(buyer, item.Id, 30m);

        var tooLow = await CounterAsync(seller, offer.Id, 25m);       // a seller goes UP from the buyer's price
        var notYourTurn = await CounterAsync(buyer, offer.Id, 20m);   // the buyer proposed this price: not theirs to answer

        Assert.Equal(HttpStatusCode.BadRequest, tooLow.StatusCode);
        Assert.False(notYourTurn.IsSuccessStatusCode);
        Assert.Empty(await MailsAsync(EmailKind.OfferCountered));
    }

    // ---------- a price is accepted ----------

    [Fact]
    public async Task WhenTheSellerAccepts_TheBuyerIsTold_WithTheHoldDuration()
    {
        var (seller, buyer, item) = await ArrangeAsync();
        var offer = await MakeOfferAsync(buyer, item.Id, 40m);

        await AcceptOfferAsync(seller, offer.Id);

        var mail = await SingleMailAsync(EmailKind.OfferAccepted, buyer);
        Assert.Equal($"Ton offre de {InSubject(40m)} sur « Robe fleurie » est acceptée", mail.Subject);
        Assert.Contains("réservé pour toi", mail.TextBody);
        Assert.Contains("48 heures", mail.TextBody);
        Assert.Contains("/compte/offres?onglet=reservations", mail.TextBody);
    }

    [Fact]
    public async Task WhenTheBuyerAcceptsACounterOffer_TheSellerIsTold()
    {
        var (seller, buyer, item) = await ArrangeAsync();
        var offer = await MakeOfferAsync(buyer, item.Id, 30m);
        var counter = (await (await CounterAsync(seller, offer.Id, 45m)).Content.ReadFromJsonAsync<OfferDto>(Json))!;

        (await AnswerAsync(buyer, counter.Id, "accept")).EnsureSuccessStatusCode();

        var mail = await SingleMailAsync(EmailKind.OfferAccepted, seller);
        Assert.Equal($"bob a accepté ta contre-offre de {InSubject(45m)}", mail.Subject);
        Assert.Contains("/compte/ventes?onglet=reservations", mail.TextBody);
    }

    [Fact]
    public async Task ARefusedAcceptance_SendsNothing()
    {
        var (seller, buyer, item) = await ArrangeAsync();
        var offer = await MakeOfferAsync(buyer, item.Id, 40m);

        var byTheProposer = await AnswerAsync(buyer, offer.Id, "accept"); // not their turn
        await AcceptOfferAsync(seller, offer.Id);
        var before = (await MailsAsync()).Count;
        var twice = await AnswerAsync(seller, offer.Id, "accept");       // already answered

        Assert.False(byTheProposer.IsSuccessStatusCode);
        Assert.False(twice.IsSuccessStatusCode);
        Assert.Equal(before, (await MailsAsync()).Count);
        Assert.Single(await MailsAsync(EmailKind.OfferAccepted));
    }

    [Fact]
    public async Task ReservingAtTheAskingPrice_TellsTheSeller()
    {
        var (seller, buyer, item) = await ArrangeAsync();

        (await PostAsync(buyer, $"/api/items/{item.Id}/reserve")).EnsureSuccessStatusCode();

        var mail = await SingleMailAsync(EmailKind.ItemReserved, seller);
        Assert.Equal("« Robe fleurie » est réservé par bob", mail.Subject);
        Assert.Contains(Money(50m), mail.TextBody);
        Assert.Contains("/compte/ventes?onglet=reservations", mail.TextBody);
        Assert.Empty(await MailsAsync(EmailKind.OfferAccepted));
    }

    // ---------- a price is refused ----------

    [Fact]
    public async Task WhenTheSellerDeclines_TheBuyerIsTold_AndWhenTheBuyerDeclinesACounter_TheSellerIsTold()
    {
        var (seller, buyer, item) = await ArrangeAsync();
        var first = await MakeOfferAsync(buyer, item.Id, 20m);

        (await AnswerAsync(seller, first.Id, "decline")).EnsureSuccessStatusCode();

        var toBuyer = await SingleMailAsync(EmailKind.OfferDeclined, buyer);
        Assert.Equal("Ton offre sur « Robe fleurie » n'a pas été acceptée", toBuyer.Subject);
        Assert.Contains($"/articles/{item.Id}", toBuyer.TextBody);

        var second = await MakeOfferAsync(buyer, item.Id, 30m);
        var counter = (await (await CounterAsync(seller, second.Id, 45m)).Content.ReadFromJsonAsync<OfferDto>(Json))!;
        (await AnswerAsync(buyer, counter.Id, "decline")).EnsureSuccessStatusCode();

        var declines = await MailsAsync(EmailKind.OfferDeclined);
        Assert.Equal(2, declines.Count);
        Assert.Equal(Email(seller), declines[1].To);
        Assert.Equal("bob a refusé ta contre-offre sur « Robe fleurie »", declines[1].Subject);
    }

    [Fact]
    public async Task DecliningTwice_SendsOnlyOneMail()
    {
        var (seller, buyer, item) = await ArrangeAsync();
        var offer = await MakeOfferAsync(buyer, item.Id, 20m);
        await AnswerAsync(seller, offer.Id, "decline");

        var again = await AnswerAsync(seller, offer.Id, "decline");

        Assert.False(again.IsSuccessStatusCode);
        Assert.Single(await MailsAsync(EmailKind.OfferDeclined));
    }

    // ---------- the others who were waiting ----------

    [Fact]
    public async Task WhenAnItemGetsReserved_EveryOtherBuyerWaitingIsToldTheirOfferIsClosed_ButNotTheOneActing_NorThoseAlreadyAnswered()
    {
        var (seller, bob, item) = await ArrangeAsync();
        var carol = await RegisterUserAsync("carol");
        var dave = await RegisterUserAsync("dave");
        var erin = await RegisterUserAsync("erin");
        var bobsOffer = await MakeOfferAsync(bob, item.Id, 40m);
        await MakeOfferAsync(carol, item.Id, 35m);
        await MakeOfferAsync(dave, item.Id, 30m);
        var erinsOffer = await MakeOfferAsync(erin, item.Id, 25m);
        await AnswerAsync(seller, erinsOffer.Id, "decline"); // answered already: nothing more to say to erin
        var before = await MailsAsync(EmailKind.OffersClosed);
        Assert.Empty(before);

        await AcceptOfferAsync(seller, bobsOffer.Id);

        var closed = await MailsAsync(EmailKind.OffersClosed);
        Assert.Equal(["carol@example.com", "dave@example.com"], closed.Select(m => m.To).Order().ToArray());
        var forCarol = closed.Single(m => m.To == "carol@example.com");
        Assert.Equal("« Robe fleurie » n'est plus disponible", forCarol.Subject);
        Assert.Contains($"Ton offre de {Money(35m)}", forCarol.TextBody);
        Assert.Contains("réservé par quelqu'un d'autre", forCarol.TextBody);
        Assert.Contains($"/articles/{item.Id}", forCarol.TextBody);
        Assert.Single(await MailsAsync(EmailKind.OfferAccepted)); // bob, once
    }

    [Fact]
    public async Task WhenABuyerReservesAtTheAskingPrice_TheirOwnPendingOfferIsClosedWithoutAMailToThem_ButOthersAreToldTheirs()
    {
        var (seller, bob, item) = await ArrangeAsync();
        var carol = await RegisterUserAsync("carol");
        await MakeOfferAsync(bob, item.Id, 30m);
        await MakeOfferAsync(carol, item.Id, 35m);

        (await PostAsync(bob, $"/api/items/{item.Id}/reserve")).EnsureSuccessStatusCode();

        var closed = Assert.Single(await MailsAsync(EmailKind.OffersClosed));
        Assert.Equal("carol@example.com", closed.To);
        Assert.Single(await MailsAsync(EmailKind.ItemReserved));
    }

    [Fact]
    public async Task MarkingAnItemSoldElsewhere_TellsTheBuyersWaiting_AndNobodyElse()
    {
        var (seller, bob, item) = await ArrangeAsync();
        var carol = await RegisterUserAsync("carol");
        await MakeOfferAsync(bob, item.Id, 30m);
        await MakeOfferAsync(carol, item.Id, 35m);

        (await PostAsync(seller, $"/api/items/{item.Id}/mark-sold")).EnsureSuccessStatusCode();

        var closed = await MailsAsync(EmailKind.OffersClosed);
        Assert.Equal(["bob@example.com", "carol@example.com"], closed.Select(m => m.To).Order().ToArray());
        Assert.All(closed, m =>
        {
            Assert.Equal("« Robe fleurie » a été vendu", m.Subject);
            Assert.Contains("a été vendu", m.TextBody);
            Assert.Contains("/catalogue", m.TextBody);
        });
        Assert.Empty(await MailsAsync(EmailKind.ItemSold)); // nobody held a reservation
    }

    // ---------- the reservation ends ----------

    [Fact]
    public async Task WhenTheSellerCancelsAReservation_TheBuyerIsTold_AndWhenTheBuyerCancels_TheSellerIsTold()
    {
        var (seller, buyer, item) = await ArrangeAsync();
        var category = await CreateCategoryAsync("Pulls");
        await MakeOfferAsync(buyer, item.Id, 40m).ContinueWith(t => AcceptOfferAsync(seller, t.Result.Id)).Unwrap();

        (await PostAsync(seller, $"/api/items/{item.Id}/cancel-reservation")).EnsureSuccessStatusCode();

        var toBuyer = await SingleMailAsync(EmailKind.ReservationCancelled, buyer);
        Assert.Equal("La réservation de « Robe fleurie » a été annulée", toBuyer.Subject);
        Assert.Contains($"/articles/{item.Id}", toBuyer.TextBody);

        var second = await CreateItemAsync(seller, category, 80m, "Pull en laine");
        (await PostAsync(buyer, $"/api/items/{second.Id}/reserve")).EnsureSuccessStatusCode();
        (await PostAsync(buyer, $"/api/items/{second.Id}/cancel-reservation")).EnsureSuccessStatusCode();

        var cancelled = await MailsAsync(EmailKind.ReservationCancelled);
        Assert.Equal(2, cancelled.Count);
        Assert.Equal(Email(seller), cancelled[1].To);
        Assert.Equal("bob a annulé sa réservation de « Pull en laine »", cancelled[1].Subject);
    }

    [Fact]
    public async Task ARefusedCancellation_SendsNothing()
    {
        var (seller, buyer, item) = await ArrangeAsync();
        var stranger = await RegisterUserAsync("carol");
        await PostAsync(buyer, $"/api/items/{item.Id}/cancel-reservation"); // not reserved yet
        (await PostAsync(buyer, $"/api/items/{item.Id}/reserve")).EnsureSuccessStatusCode();

        var byAStranger = await PostAsync(stranger, $"/api/items/{item.Id}/cancel-reservation");

        Assert.Equal(HttpStatusCode.Forbidden, byAStranger.StatusCode);
        Assert.Empty(await MailsAsync(EmailKind.ReservationCancelled));
    }

    [Fact]
    public async Task AReservationThatExpires_TellsTheSellerAndTheBuyer()
    {
        var (seller, buyer, item) = await ArrangeAsync();
        var offer = await MakeOfferAsync(buyer, item.Id, 40m);
        await AcceptOfferAsync(seller, offer.Id);
        await AgeReservationAsync(offer.Id);

        var released = await ExpireAsync();

        Assert.Equal(1, released);
        var mails = await MailsAsync(EmailKind.ReservationExpired);
        Assert.Equal(["alice@example.com", "bob@example.com"], mails.Select(m => m.To).Order().ToArray());
        Assert.Equal("La réservation de « Robe fleurie » a expiré", mails.Single(m => m.To == Email(seller)).Subject);
        Assert.Equal("Ta réservation de « Robe fleurie » a expiré", mails.Single(m => m.To == Email(buyer)).Subject);
        Assert.Contains("au bout de 48 heures", mails.Single(m => m.To == Email(buyer)).TextBody);
    }

    [Fact]
    public async Task AnItemSoldJustBeforeTheExpiry_IsLeftAloneAndSendsNoExpiryMail()
    {
        var (seller, buyer, item) = await ArrangeAsync();
        var offer = await MakeOfferAsync(buyer, item.Id, 40m);
        await AcceptOfferAsync(seller, offer.Id);
        await AgeReservationAsync(offer.Id);
        await SetItemStatusAsync(item.Id, ItemStatus.Sold);

        var released = await ExpireAsync();

        Assert.Equal(0, released);
        Assert.Empty(await MailsAsync(EmailKind.ReservationExpired));
    }

    [Fact]
    public async Task ClosingTheSaleOfAReservedItem_TellsTheBuyer()
    {
        var (seller, buyer, item) = await ArrangeAsync();
        var offer = await MakeOfferAsync(buyer, item.Id, 40m);
        await AcceptOfferAsync(seller, offer.Id);

        (await PostAsync(seller, $"/api/items/{item.Id}/mark-sold")).EnsureSuccessStatusCode();

        var mail = await SingleMailAsync(EmailKind.ItemSold, buyer);
        Assert.Equal("Vente conclue : « Robe fleurie »", mail.Subject);
        Assert.Contains("/compte/offres?onglet=achats", mail.TextBody);
        Assert.Empty(await MailsAsync(EmailKind.OffersClosed));
    }

    [Fact]
    public async Task MarkingSoldTwice_SendsOnlyOneMail()
    {
        var (seller, buyer, item) = await ArrangeAsync();
        var offer = await MakeOfferAsync(buyer, item.Id, 40m);
        await AcceptOfferAsync(seller, offer.Id);
        await PostAsync(seller, $"/api/items/{item.Id}/mark-sold");

        var again = await PostAsync(seller, $"/api/items/{item.Id}/mark-sold");

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Single(await MailsAsync(EmailKind.ItemSold));
    }

    // ---------- every mail ----------

    [Fact]
    public async Task EveryMail_ComesWithAnHtmlAndATextBody_AndAnAbsoluteLink()
    {
        var (seller, buyer, item) = await ArrangeAsync();
        var offer = await MakeOfferAsync(buyer, item.Id, 40m);
        await AcceptOfferAsync(seller, offer.Id);

        var mails = await MailsAsync();

        Assert.NotEmpty(mails);
        Assert.All(mails, m =>
        {
            Assert.False(string.IsNullOrWhiteSpace(m.HtmlBody));
            Assert.Matches(@"https?://\S+", m.TextBody);
            Assert.Null(m.SentAt); // queued: the worker sends it, not the request
        });
    }

    [Fact]
    public async Task AnItemTitleWithMarkup_IsEscapedInTheHtml_AndLeftReadableInTheSubject()
    {
        // A title is written by somebody else: it must never become markup in the mail of another person
        var (_, buyer, item) = await ArrangeAsync(title: "<b>Robe</b> & co");

        await MakeOfferAsync(buyer, item.Id, 40m);

        var mail = Assert.Single(await MailsAsync(EmailKind.OfferReceived));
        Assert.Contains("&lt;b&gt;Robe&lt;/b&gt; &amp; co", mail.HtmlBody);
        Assert.DoesNotContain("<b>Robe</b>", mail.HtmlBody);
        Assert.Contains("<b>Robe</b> & co", mail.Subject); // a subject is plain text, not HTML
    }

    // ---------- helpers ----------

    private Task AgeReservationAsync(Guid offerId) =>
        WithDbAsync(async db =>
        {
            db.Offers.Single(o => o.Id == offerId).RespondedAt = DateTime.UtcNow.AddHours(-49);
            await db.SaveChangesAsync();
        });

    private async Task<int> ExpireAsync()
    {
        using var scope = Fixture.Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IReservationService>()
            .ExpireStaleAsync(DateTime.UtcNow.AddHours(-48), CancellationToken.None);
    }
}
