namespace JP.Api.Services;

/// <summary>Bound to the "Shops" section of appsettings.</summary>
public class ShopOptions
{
    public const string SectionName = "Shops";

    /// <summary>How many shops one account may own. Paused shops count too.</summary>
    public int MaxPerUser { get; set; } = 2;
}
