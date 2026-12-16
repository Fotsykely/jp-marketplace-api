namespace JP.Api.Services;

/// <summary>Bound to the "Payments" section of appsettings.</summary>
public class PaymentsOptions
{
    public const string SectionName = "Payments";

    /// <summary>
    /// Online payment through Stripe. Off by default: the buyer pays the seller in person at handover,
    /// so nobody can take money without giving the item. While it is off, the checkout endpoint answers 404.
    /// The webhook stays reachable so that anything Stripe still has to say about an older session is handled.
    /// </summary>
    public bool Enabled { get; set; }
}
