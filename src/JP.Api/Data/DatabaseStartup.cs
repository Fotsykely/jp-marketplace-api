namespace JP.Api.Data;

/// <summary>When the API brings the database schema up to date by itself, at startup.</summary>
public static class DatabaseStartup
{
    public const string MigrateOnStartupSetting = "Database:MigrateOnStartup";

    /// <summary>
    /// Always in Development (with the demo data, see Program.cs). Elsewhere only when asked with
    /// <c>Database__MigrateOnStartup=true</c>: the tests migrate their own database, and a production deploy decides.
    /// </summary>
    public static bool ShouldMigrate(IHostEnvironment environment, IConfiguration configuration) =>
        environment.IsDevelopment() || configuration.GetValue<bool>(MigrateOnStartupSetting);
}
