using JP.Api.Services.Mailing;

namespace JP.Api.UnitTests.Services;

public class NegotiationEmailsTests
{
    private const string Link = "https://jp.test/compte/ventes";
    private static readonly TimeSpan TwoDays = TimeSpan.FromHours(48);

    private static IEnumerable<(string Name, EmailContent Mail)> AllMails() =>
    [
        ("OfferReceived", NegotiationEmails.OfferReceived("alice", "bob", "Robe", "40 Ar", "50 Ar", Link)),
        ("CounterOfferToBuyer", NegotiationEmails.CounterOfferToBuyer("bob", "alice", "Robe", "45 Ar", Link)),
        ("CounterOfferToSeller", NegotiationEmails.CounterOfferToSeller("alice", "bob", "Robe", "38 Ar", Link)),
        ("OfferAcceptedToBuyer", NegotiationEmails.OfferAcceptedToBuyer("bob", "alice", "Robe", "40 Ar", TwoDays, Link)),
        ("CounterAcceptedToSeller", NegotiationEmails.CounterAcceptedToSeller("alice", "bob", "Robe", "45 Ar", TwoDays, Link)),
        ("ReservedAtAskingPrice", NegotiationEmails.ReservedAtAskingPrice("alice", "bob", "Robe", "50 Ar", TwoDays, Link)),
        ("OfferDeclinedToBuyer", NegotiationEmails.OfferDeclinedToBuyer("bob", "alice", "Robe", "20 Ar", Link)),
        ("CounterDeclinedToSeller", NegotiationEmails.CounterDeclinedToSeller("alice", "bob", "Robe", "45 Ar", Link)),
        ("OfferClosedBecauseReserved", NegotiationEmails.OfferClosedBecauseReserved("carol", "Robe", "35 Ar", Link)),
        ("OfferClosedBecauseSold", NegotiationEmails.OfferClosedBecauseSold("carol", "Robe", "35 Ar", Link)),
        ("ReservationCancelledToBuyer", NegotiationEmails.ReservationCancelledToBuyer("bob", "alice", "Robe", Link)),
        ("ReservationCancelledToSeller", NegotiationEmails.ReservationCancelledToSeller("alice", "bob", "Robe", Link)),
        ("ReservationExpiredToSeller", NegotiationEmails.ReservationExpiredToSeller("alice", "bob", "Robe", TwoDays, Link)),
        ("ReservationExpiredToBuyer", NegotiationEmails.ReservationExpiredToBuyer("bob", "Robe", TwoDays, Link)),
        ("ItemSold", NegotiationEmails.ItemSold("bob", "alice", "Robe", Link))
    ];

    public static TheoryData<string> Names => new(AllMails().Select(m => m.Name));

    [Theory]
    [MemberData(nameof(Names))]
    public void EveryMail_HasASubject_AHtmlBody_AndATextBodyWithItsLink(string name)
    {
        var mail = AllMails().Single(m => m.Name == name).Mail;

        Assert.False(string.IsNullOrWhiteSpace(mail.Subject));
        Assert.DoesNotContain('\n', mail.Subject);
        Assert.Contains("<html", mail.Html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(Link, mail.Text);
        Assert.Contains(Link, mail.Html);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void EveryMail_GreetsThePersonByName_InFrenchWithTu(string name)
    {
        var mail = AllMails().Single(m => m.Name == name).Mail;

        Assert.Matches(@"Bonjour (alice|bob|carol),", mail.Text);
        Assert.DoesNotContain("vous ", mail.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnItemTitleAndAUserName_AreEncodedInTheHtml()
    {
        var mail = NegotiationEmails.OfferReceived("<i>alice</i>", "bob & co", "<script>alert(1)</script>", "40 Ar", "50 Ar", Link);

        Assert.DoesNotContain("<script>", mail.Html);
        Assert.DoesNotContain("<i>alice</i>", mail.Html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", mail.Html);
        Assert.Contains("bob &amp; co", mail.Html);
    }

    [Fact]
    public void ALinkThatIsNotHttp_IsRefused() =>
        Assert.Throws<ArgumentException>(() =>
            NegotiationEmails.ItemSold("bob", "alice", "Robe", "javascript:alert(1)"));

    [Theory]
    [InlineData(1, "1 heure")]
    [InlineData(2, "2 heures")]
    [InlineData(48, "48 heures")]   // the default: kept in hours, as people say it
    [InlineData(72, "72 heures")]
    [InlineData(96, "4 jours")]
    [InlineData(168, "7 jours")]
    public void TheHoldDuration_IsWrittenOutInWords(int hours, string expected)
    {
        var mail = NegotiationEmails.OfferAcceptedToBuyer("bob", "alice", "Robe", "40 Ar", TimeSpan.FromHours(hours), Link);

        Assert.Contains($"dans les {expected}", mail.Text);
    }

    [Fact]
    public void AHoldShorterThanAnHour_IsStillWrittenAsOneHour()
    {
        var mail = NegotiationEmails.ReservationExpiredToBuyer("bob", "Robe", TimeSpan.FromMinutes(10), Link);

        Assert.Contains("au bout de 1 heure", mail.Text);
    }

    [Fact]
    public void TheSellersAcceptedMail_PointsToThePhoneNumberInTheReservationsTab_NotToTheNumberItself()
    {
        var mail = NegotiationEmails.OfferAcceptedToBuyer("bob", "alice", "Robe", "40 Ar", TwoDays, Link);

        Assert.Contains("numéro de téléphone", mail.Text);
        Assert.DoesNotMatch(@"\d{2} ?\d{2} ?\d{3} ?\d{2}", mail.Text); // a number is never copied into a mail
    }
}
