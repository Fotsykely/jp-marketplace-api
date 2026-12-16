namespace JP.Api.Services;

/// <summary>Bound to the "Reservations" section of appsettings.</summary>
public class ReservationLimitOptions
{
    public const string SectionName = "Reservations";

    /// <summary>
    /// How many items one buyer can have reserved at the same time (accepted offer, item still
    /// <c>Reserved</c>). It stops fake buyers from locking a whole catalogue for 48 hours.
    /// </summary>
    public int MaxActivePerBuyer { get; set; } = 3;
}
