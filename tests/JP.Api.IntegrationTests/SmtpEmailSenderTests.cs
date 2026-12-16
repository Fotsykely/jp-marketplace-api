using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using JP.Api.Services.Mailing;
using Microsoft.Extensions.Options;

namespace JP.Api.IntegrationTests;

/// <summary>A real SMTP server (Mailpit, the one of docker-compose) for the whole class.</summary>
public sealed class MailpitFixture : IAsyncLifetime
{
    private readonly IContainer _mailpit = new ContainerBuilder("axllent/mailpit:v1.35.1")
        .WithPortBinding(1025, true)
        .WithPortBinding(8025, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8025).ForPath("/livez")))
        .Build();

    public HttpClient Http { get; } = new();
    public int SmtpPort => _mailpit.GetMappedPublicPort(1025);
    public string ApiUrl(string path) => $"http://localhost:{_mailpit.GetMappedPublicPort(8025)}{path}";

    public Task InitializeAsync() => _mailpit.StartAsync();

    public async Task DisposeAsync()
    {
        Http.Dispose();
        await _mailpit.DisposeAsync();
    }
}

/// <summary>SmtpEmailSender talking to a real SMTP server: what arrives is what a mail client would read.</summary>
public class SmtpEmailSenderTests(MailpitFixture mailpit) : IClassFixture<MailpitFixture>
{
    private SmtpEmailSender NewSender(Action<EmailOptions>? configure = null)
    {
        var options = new EmailOptions
        {
            FromAddress = "no-reply@jp.test",
            FromName = "JP Marketplace",
            Smtp = new SmtpOptions { Host = "localhost", Port = mailpit.SmtpPort, Security = SmtpSecurity.None }
        };
        configure?.Invoke(options);
        return new SmtpEmailSender(Options.Create(options));
    }

    /// <summary>Each test writes to its own address, so tests sharing the server never see each other's mails.</summary>
    private static string NewRecipient() => $"{Guid.NewGuid():N}@example.com";

    private async Task<JsonElement> WaitForMessageAsync(string recipient)
    {
        for (var i = 0; i < 50; i++)
        {
            var list = await mailpit.Http.GetFromJsonAsync<JsonElement>(
                mailpit.ApiUrl($"/api/v1/search?query={Uri.EscapeDataString($"to:{recipient}")}"));
            if (list.GetProperty("messages").GetArrayLength() > 0)
            {
                var id = list.GetProperty("messages")[0].GetProperty("ID").GetString();
                return await mailpit.Http.GetFromJsonAsync<JsonElement>(mailpit.ApiUrl($"/api/v1/message/{id}"));
            }
            await Task.Delay(100);
        }
        throw new TimeoutException($"No mail for {recipient} reached the SMTP server.");
    }

    [Fact]
    public async Task SendAsync_DeliversTheSenderTheSubjectAndBothVersionsOfTheBody()
    {
        var to = NewRecipient();

        await NewSender().SendAsync(
            new EmailMessage(to, "Réinitialise ton mot de passe", "<p>Salut, clique ici : é à ç</p>", "Salut, clique ici : é à ç"),
            CancellationToken.None);

        var message = await WaitForMessageAsync(to);
        Assert.Equal("no-reply@jp.test", message.GetProperty("From").GetProperty("Address").GetString());
        Assert.Equal("JP Marketplace", message.GetProperty("From").GetProperty("Name").GetString());
        Assert.Equal(to, message.GetProperty("To")[0].GetProperty("Address").GetString());
        // Accents survive the encoding of the subject and of the body
        Assert.Equal("Réinitialise ton mot de passe", message.GetProperty("Subject").GetString());
        Assert.Contains("<p>Salut, clique ici : é à ç</p>", message.GetProperty("HTML").GetString());
        Assert.Contains("Salut, clique ici : é à ç", message.GetProperty("Text").GetString());
    }

    [Fact]
    public async Task SendAsync_WithOnlyAPlainTextBody_StillDelivers()
    {
        var to = NewRecipient();

        await NewSender().SendAsync(new EmailMessage(to, "Texte seul", null, "Juste du texte"), CancellationToken.None);

        var message = await WaitForMessageAsync(to);
        Assert.Contains("Juste du texte", message.GetProperty("Text").GetString());
    }

    [Fact]
    public async Task SendAsync_RendersTheTemplateIntoAReadableMail()
    {
        // The whole path: the layout, then SMTP
        var to = NewRecipient();
        var content = EmailRenderer.Render(new EmailTemplate(
            "Bienvenue sur JP Marketplace", "Bienvenue", ["Ton compte est prêt."],
            new EmailAction("Confirmer mon adresse", "https://jp.test/confirmer-email?uid=1&token=abc")));

        await NewSender().SendAsync(new EmailMessage(to, content.Subject, content.Html, content.Text), CancellationToken.None);

        var message = await WaitForMessageAsync(to);
        Assert.Contains("Confirmer mon adresse", message.GetProperty("HTML").GetString());
        Assert.Contains("https://jp.test/confirmer-email?uid=1&token=abc", message.GetProperty("Text").GetString());
    }

    [Fact]
    public async Task SendAsync_WithoutAHost_Throws()
    {
        var sender = NewSender(o => o.Smtp.Host = "");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sender.SendAsync(new EmailMessage(NewRecipient(), "s", null, "t"), CancellationToken.None));

        Assert.Contains("Email:Smtp:Host", error.Message);
    }

    [Fact]
    public async Task SendAsync_WithoutASenderAddress_Throws()
    {
        var sender = NewSender(o => o.FromAddress = "");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sender.SendAsync(new EmailMessage(NewRecipient(), "s", null, "t"), CancellationToken.None));

        Assert.Contains("Email:FromAddress", error.Message);
    }

    [Fact]
    public async Task SendAsync_WithCredentialsOnAnUnencryptedConnection_RefusesBeforeConnecting()
    {
        // A misconfiguration must never put the Resend API key on the network in clear text
        var sender = NewSender(o =>
        {
            o.Smtp.UserName = "resend";
            o.Smtp.Password = "re_secret";
            o.Smtp.Security = SmtpSecurity.None;
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sender.SendAsync(new EmailMessage(NewRecipient(), "s", null, "t"), CancellationToken.None));

        Assert.Contains("unencrypted", error.Message);
        Assert.DoesNotContain("re_secret", error.Message);
    }

    [Fact]
    public async Task SendAsync_WithAUserNameButNoPassword_SaysWhatIsMissing_BeforeConnecting()
    {
        var sender = NewSender(o =>
        {
            o.Smtp.UserName = "resend";
            o.Smtp.Password = null;
            o.Smtp.Security = SmtpSecurity.StartTls;
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sender.SendAsync(new EmailMessage(NewRecipient(), "s", null, "t"), CancellationToken.None));

        Assert.Contains("Email:Smtp:Password", error.Message);
        Assert.Contains("API key", error.Message);
    }

    [Fact]
    public async Task SendAsync_WhenTheServerIsUnreachable_Throws_SoTheOutboxCanRetry()
    {
        var closedPort = GetClosedPort();
        var sender = NewSender(o => o.Smtp.Port = closedPort);

        await Assert.ThrowsAnyAsync<Exception>(() =>
            sender.SendAsync(new EmailMessage(NewRecipient(), "s", null, "t"), CancellationToken.None));
    }

    [Fact]
    public async Task SendAsync_WithAnInvalidRecipient_Throws()
    {
        await Assert.ThrowsAnyAsync<Exception>(() =>
            NewSender().SendAsync(new EmailMessage("not an address", "s", null, "t"), CancellationToken.None));
    }

    private static int GetClosedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
