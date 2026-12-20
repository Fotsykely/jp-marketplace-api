using JP.Api.Data;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace JP.Api.UnitTests.Services;

/// <summary>When the API migrates its database at startup.</summary>
public class DatabaseStartupTests
{
    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "JP.Api";
        public string ContentRootPath { get; set; } = "";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private static bool Should(string environment, string? setting)
    {
        var values = new Dictionary<string, string?>();
        if (setting is not null) values[DatabaseStartup.MigrateOnStartupSetting] = setting;
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        return DatabaseStartup.ShouldMigrate(new FakeEnvironment(environment), config);
    }

    [Fact]
    public void Development_AlwaysMigrates() => Assert.True(Should("Development", null));

    [Theory]
    [InlineData("Production")]
    [InlineData("Testing")]
    public void OtherEnvironments_DoNotMigrate_ByDefault(string environment) => Assert.False(Should(environment, null));

    [Fact]
    public void Production_Migrates_WhenAskedTo() => Assert.True(Should("Production", "true"));

    [Fact]
    public void Production_DoesNotMigrate_WhenToldNo() => Assert.False(Should("Production", "false"));
}
