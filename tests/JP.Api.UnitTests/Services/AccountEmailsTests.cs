using JP.Api.Services.Mailing;

namespace JP.Api.UnitTests.Services;

public class AccountEmailsTests
{
    private const string Link = "https://jp.test/mot-de-passe/nouveau?uid=1&token=abc";

    [Fact]
    public void PasswordReset_HasTheLinkTheNameAndTheLifespan()
    {
        var mail = AccountEmails.PasswordReset("alice", Link);

        Assert.Equal("Réinitialise ton mot de passe", mail.Subject);
        Assert.Contains("alice", mail.Text);
        Assert.Contains(Link, mail.Text);
        Assert.Contains("1 heure", mail.Text); // quoted from PasswordResetLifespan, not typed twice
        Assert.Contains("Ignore ce message", mail.Text);
    }

    [Fact]
    public void PasswordReset_EncodesAUserNameThatLooksLikeMarkup()
    {
        var mail = AccountEmails.PasswordReset("<b>x</b>", Link);

        Assert.DoesNotContain("<b>x</b>", mail.Html);
        Assert.Contains("&lt;b&gt;x&lt;/b&gt;", mail.Html);
    }

    [Fact]
    public void PasswordChanged_TellsTheSessionsAreCut_AndLinksToTheRecoveryPage()
    {
        var mail = AccountEmails.PasswordChanged("alice", "https://jp.test/mot-de-passe-oublie");

        Assert.Equal("Ton mot de passe a été modifié", mail.Subject);
        Assert.Contains("déconnecté de tous tes appareils", mail.Text);
        Assert.Contains("https://jp.test/mot-de-passe-oublie", mail.Text);
    }

    private const string ConfirmLink = "https://jp.test/confirmer-email?uid=1&token=abc";

    [Fact]
    public void Welcome_GreetsByName_ExplainsWhyToConfirm_AndCarriesTheLink()
    {
        var mail = AccountEmails.Welcome("alice", ConfirmLink);

        Assert.Equal("Bienvenue sur JP Marketplace", mail.Subject);
        Assert.Contains("alice", mail.Text);
        Assert.Contains(ConfirmLink, mail.Text);
        Assert.Contains("3 jours", mail.Text); // quoted from EmailConfirmationLifespan
        Assert.Contains("publier un article", mail.Text);
        Assert.Contains("Confirmer mon adresse", mail.Html);
    }

    [Fact]
    public void WelcomeConfirmed_HasNoConfirmationLink_AndExplainsThereIsNoPassword()
    {
        var mail = AccountEmails.WelcomeConfirmed("jean", "https://jp.test");

        Assert.Equal("Bienvenue sur JP Marketplace", mail.Subject);
        Assert.Contains("jean", mail.Text);
        Assert.Contains("déjà confirmée", mail.Text);
        Assert.Contains("Mot de passe oublié", mail.Text);
        Assert.DoesNotContain("confirmer-email", mail.Text);
        Assert.Contains("https://jp.test", mail.Text); // the button goes to the site
    }

    [Fact]
    public void ConfirmEmail_HasItsOwnSubject_AndTheLink()
    {
        var mail = AccountEmails.ConfirmEmail("alice", ConfirmLink);

        Assert.Equal("Confirme ton adresse e-mail", mail.Subject);
        Assert.Contains(ConfirmLink, mail.Text);
        Assert.Contains("3 jours", mail.Text);
    }

    [Fact]
    public void Welcome_EncodesAUserNameThatLooksLikeMarkup()
    {
        var mail = AccountEmails.Welcome("<img src=x onerror=alert(1)>", ConfirmLink);

        Assert.DoesNotContain("<img", mail.Html);
    }

    [Fact]
    public void Lifespans_AreWhatTheSiteAnnounces()
    {
        Assert.Equal(TimeSpan.FromHours(1), AccountEmails.PasswordResetLifespan);
        Assert.Equal(TimeSpan.FromDays(3), AccountEmails.EmailConfirmationLifespan);
        Assert.Equal(TimeSpan.FromMinutes(2), AccountEmails.ResendDelay);
    }
}
