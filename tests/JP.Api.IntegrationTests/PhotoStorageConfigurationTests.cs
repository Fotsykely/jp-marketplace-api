using JP.Api.IntegrationTests.Infrastructure;
using JP.Api.Services;
using Microsoft.Extensions.DependencyInjection;

namespace JP.Api.IntegrationTests;

/// <summary>Which photo storage starts, and the refusal to start with a half-written R2 configuration.</summary>
public class PhotoStorageConfigurationTests(IntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    private static readonly Dictionary<string, string> CompleteR2 = new()
    {
        ["PhotoStorage:Provider"] = "R2",
        ["PhotoStorage:R2:AccountId"] = "0123456789abcdef",
        ["PhotoStorage:R2:AccessKeyId"] = "key-id",
        ["PhotoStorage:R2:SecretAccessKey"] = "key-secret",
        ["PhotoStorage:R2:Bucket"] = "jp-photos",
        ["PhotoStorage:R2:PublicBaseUrl"] = "https://images.example.com"
    };

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> With(Dictionary<string, string> settings) =>
        Fixture.Factory.WithWebHostBuilder(b =>
        {
            foreach (var (key, value) in settings) b.UseSetting(key, value);
        });

    [Fact]
    public void ByDefault_PhotosAreKeptOnTheLocalDisk()
    {
        var storage = Fixture.Factory.Services.GetRequiredService<IPhotoStorage>();

        Assert.IsType<LocalPhotoStorage>(storage);
    }

    [Fact]
    public void WithACompleteR2Configuration_PhotosGoToR2()
    {
        using var factory = With(CompleteR2);

        Assert.IsType<R2PhotoStorage>(factory.Services.GetRequiredService<IPhotoStorage>());
    }

    [Fact]
    public void R2WithAMissingSetting_RefusesToStart_AndNamesTheSetting()
    {
        var settings = new Dictionary<string, string>(CompleteR2) { ["PhotoStorage:R2:Bucket"] = "" };

        var error = Assert.Throws<InvalidOperationException>(() => With(settings).CreateClient());

        Assert.Contains("PhotoStorage:R2:Bucket", error.Message);
    }

    [Fact]
    public void AnUnknownProvider_RefusesToStart()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => With(new() { ["PhotoStorage:Provider"] = "Dropbox" }).CreateClient());

        Assert.Contains("Dropbox", error.Message);
    }
}
