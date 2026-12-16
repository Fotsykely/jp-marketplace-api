namespace JP.Api.Entities;

/// <summary>A listing (an item put up for sale).</summary>
public class Item
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Title { get; set; }
    public required string Description { get; set; }
    public decimal Price { get; set; }
    public string? Brand { get; set; }
    public string? Size { get; set; }
    public ItemCondition Condition { get; set; }
    public ItemStatus Status { get; set; } = ItemStatus.Available;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }

    public int CategoryId { get; set; }
    public Category Category { get; set; } = null!;

    /// <summary>Always equal to <c>Shop.OwnerId</c>. Kept so ownership checks, offers and payments keep working unchanged.</summary>
    public Guid SellerId { get; set; }
    public User Seller { get; set; } = null!;

    public Guid ShopId { get; set; }
    public Shop Shop { get; set; } = null!;

    public List<ItemPhoto> Photos { get; set; } = [];

    // The state machine: the only legal status changes. Everything else is refused.
    //   Available -> Reserved   (a buyer reserves, or an offer is accepted)
    //   Available -> Sold       (the seller says it sold elsewhere: Facebook, a friend...)
    //   Reserved  -> Sold       (the seller confirms the handover)
    //   Reserved  -> Available  (reservation cancelled or expired)
    // Notably NOT allowed: anything out of Sold. It is a dead end.
    private static readonly Dictionary<ItemStatus, ItemStatus[]> AllowedTransitions = new()
    {
        [ItemStatus.Available] = [ItemStatus.Reserved, ItemStatus.Sold],
        [ItemStatus.Reserved] = [ItemStatus.Sold, ItemStatus.Available],
        [ItemStatus.Sold] = []
    };

    public bool CanTransitionTo(ItemStatus next) => AllowedTransitions[Status].Contains(next);

    /// <summary>Changes the status if the transition is legal; returns false (and changes nothing) otherwise.</summary>
    public bool TryTransitionTo(ItemStatus next)
    {
        if (!CanTransitionTo(next)) return false;
        Status = next;
        UpdatedAt = DateTime.UtcNow;
        return true;
    }
}

/// <summary>Photo of a listing. Step 3: real upload (local storage, then S3/Azure Blob).</summary>
public class ItemPhoto
{
    public int Id { get; set; }
    public required string Url { get; set; }
    public int Position { get; set; }

    public Guid ItemId { get; set; }
    public Item Item { get; set; } = null!;
}
