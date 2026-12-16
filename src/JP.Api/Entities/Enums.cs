namespace JP.Api.Entities;

/// <summary>Condition of the item, as on Vinted.</summary>
public enum ItemCondition
{
    NewWithTags,   // New with tags
    NewWithoutTags,// New without tags
    VeryGood,      // Very good condition
    Good,          // Good condition
    Satisfactory   // Satisfactory
}

/// <summary>Lifecycle of a listing.</summary>
public enum ItemStatus
{
    Available, // For sale
    Reserved,  // Reserved (payment in progress)
    Sold       // Sold
}

/// <summary>Visibility of a shop.</summary>
public enum ShopStatus
{
    Active, // Storefront and items are visible
    Paused  // Storefront hidden, items out of the catalogue; sales already in progress carry on
}

/// <summary>Lifecycle of a price offer. Pending is the only state that can still change.</summary>
public enum OfferStatus
{
    Pending,   // Waiting for the other party (the seller, or the buyer after a counter-offer)
    Accepted,  // The other party agreed to the price
    Declined,  // The other party refused (or another offer was accepted)
    Cancelled, // Was accepted, then the reservation was cancelled
    Countered  // Answered with another price: the new proposal is a new offer
}

/// <summary>Who put a price on the table. The other party is the one who has to answer.</summary>
public enum OfferParty
{
    Buyer,
    Seller
}

/// <summary>What an e-mail is for. Stored as text, so adding a kind needs no migration.</summary>
public enum EmailKind
{
    Welcome,          // account created
    ConfirmEmail,     // link to confirm the address
    PasswordReset,    // link to choose a new password
    PasswordChanged,  // the password was just changed

    // Negotiation and reservation: told to the person who did NOT act (stored as text, so adding a kind needs no migration)
    OfferReceived,        // a buyer made an offer: tells the seller
    OfferCountered,       // the other party answered with another price
    OfferAccepted,        // the price was accepted and the item is reserved: tells who proposed it
    OfferDeclined,        // the price was refused: tells who proposed it
    ItemReserved,         // a buyer reserved at the asking price: tells the seller
    OffersClosed,         // a pending offer will never be answered (item reserved by someone else, or sold)
    ReservationCancelled, // one party cancelled the reservation: tells the other
    ReservationExpired,   // nobody concluded in time: tells both
    ItemSold              // the seller closed the sale: tells the buyer
}

/// <summary>Lifecycle of a Stripe payment.</summary>
public enum PaymentStatus
{
    Pending,   // Checkout Session created, buyer has not paid yet
    Succeeded, // Stripe confirmed the payment, the item is sold
    Expired,   // The buyer did not pay before the session expired
    Refunded   // Paid too late (reservation already released): money sent back automatically
}
