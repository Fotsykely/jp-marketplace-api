using JP.Api.Services.Mailing;

namespace JP.Api.UnitTests.Services;

public class EmailRendererTests
{
    private const string Evil = "<script>alert(1)</script> \"quoted\" & co";

    private static EmailTemplate Template(
        string subject = "Bienvenue", string heading = "Bienvenue", string[]? paragraphs = null,
        EmailAction? action = null, string? footnote = null) =>
        new(subject, heading, paragraphs ?? ["Ton compte est prêt."], action, footnote);

    [Fact]
    public void Render_EncodesEveryValueInTheHtml()
    {
        var content = EmailRenderer.Render(Template(
            subject: Evil, heading: Evil, paragraphs: [Evil],
            action: new EmailAction(Evil, "https://jp.test/a?x=1&y=2"), footnote: Evil));

        // A user name or an item title can contain anything: nothing may become markup
        Assert.DoesNotContain("<script>", content.Html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", content.Html);
        Assert.Contains("&quot;quoted&quot;", content.Html);
    }

    [Fact]
    public void Render_PutsTheLinkInTheButtonAndInTheText()
    {
        var content = EmailRenderer.Render(Template(
            action: new EmailAction("Confirmer mon adresse", "https://jp.test/confirmer-email?uid=1&token=a-b_c")));

        // In HTML the & of the query string is encoded, in plain text it is left as it is
        Assert.Contains("href=\"https://jp.test/confirmer-email?uid=1&amp;token=a-b_c\"", content.Html);
        Assert.Contains("Confirmer mon adresse", content.Html);
        Assert.Contains("https://jp.test/confirmer-email?uid=1&token=a-b_c", content.Text);
        Assert.Contains("Confirmer mon adresse :", content.Text);
    }

    [Fact]
    public void Render_WithoutAnAction_HasNoButtonAndNoLink()
    {
        var content = EmailRenderer.Render(Template());

        Assert.DoesNotContain("href=", content.Html);
        Assert.DoesNotContain("http", content.Text);
    }

    [Fact]
    public void Render_TextVersion_HasNoMarkup_AndKeepsTheContent()
    {
        var content = EmailRenderer.Render(Template(
            heading: "Ton mot de passe", paragraphs: ["Première phrase.", "Deuxième phrase."], footnote: "Ignore ce message sinon."));

        Assert.DoesNotContain("<", content.Text);
        Assert.Contains("TON MOT DE PASSE", content.Text);
        Assert.Contains("Première phrase.", content.Text);
        Assert.Contains("Deuxième phrase.", content.Text);
        Assert.Contains("Ignore ce message sinon.", content.Text);
    }

    [Fact]
    public void Render_HtmlIsAFrenchDocumentWithTheBrand()
    {
        var content = EmailRenderer.Render(Template());

        Assert.StartsWith("<!DOCTYPE html>", content.Html);
        Assert.Contains("""<html lang="fr">""", content.Html);
        Assert.Contains("JP Marketplace", content.Html);
        Assert.Contains("#ffd400", content.Html); // the brand yellow of the site
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("/relative/path")]
    [InlineData("ftp://jp.test/file")]
    [InlineData("mailto:someone@jp.test")]
    [InlineData("not a url")]
    [InlineData("")]
    public void Render_RefusesALinkThatIsNotAnAbsoluteHttpUrl(string url)
    {
        var template = Template(action: new EmailAction("Cliquer", url));

        Assert.Throws<ArgumentException>(() => EmailRenderer.Render(template));
    }

    [Theory]
    [InlineData("http://localhost:3000/a")]
    [InlineData("https://jp.test/a")]
    public void Render_AcceptsHttpAndHttpsLinks(string url)
    {
        var content = EmailRenderer.Render(Template(action: new EmailAction("Cliquer", url)));

        Assert.Contains(url, content.Text);
    }

    [Fact]
    public void Render_SubjectAndHeadingStayOnOneLine()
    {
        // A line break in a subject must not be able to start another mail header ("Bcc: ...")
        var content = EmailRenderer.Render(Template(subject: "Offre\r\nBcc: evil@example.com\n sur ton article", heading: "A\r\nB"));

        Assert.DoesNotContain('\r', content.Subject);
        Assert.DoesNotContain('\n', content.Subject);
        Assert.Equal("Offre Bcc: evil@example.com sur ton article", content.Subject);
        Assert.Contains("A B", content.Text);
    }

    [Fact]
    public void Render_TruncatesALongSubjectToWhatTheColumnHolds()
    {
        var content = EmailRenderer.Render(Template(subject: new string('x', 500)));

        Assert.Equal(200, content.Subject.Length);
        Assert.EndsWith("…", content.Subject);
    }

    [Fact]
    public void Render_KeepsAShortSubjectAsItIs()
    {
        Assert.Equal("Bienvenue", EmailRenderer.Render(Template(subject: "  Bienvenue  ")).Subject);
    }
}
