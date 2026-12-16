using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using JP.Api.Entities;

namespace JP.Api.Data;

/// <summary>Demo data so there is something to display from the very first launch.</summary>
public static class SeedData
{
    // Demo password shared by the seeded accounts (dev only)
    private const string DemoPassword = "Password123!";

    public static async Task SeedAsync(AppDbContext db, UserManager<User> userManager)
    {
        if (await db.Categories.AnyAsync()) return;

        var femmes = new Category { Name = "Femmes", Slug = "femmes" };
        var hommes = new Category { Name = "Hommes", Slug = "hommes" };
        var robes = new Category { Name = "Robes", Slug = "femmes-robes", Parent = femmes };
        var vestes = new Category { Name = "Vestes", Slug = "hommes-vestes", Parent = hommes };
        var baskets = new Category { Name = "Baskets", Slug = "hommes-baskets", Parent = hommes };
        db.Categories.AddRange(femmes, hommes, robes, vestes, baskets);

        // Demo phone numbers and confirmed addresses (no mail can reach @jp-marketplace.dev), so the two demo users
        // can reserve from each other right away
        var alice = new User
        {
            UserName = "alice", Email = "alice@jp-marketplace.dev", EmailConfirmed = true,
            City = "Antananarivo", PhoneNumber = "034 12 345 67"
        };
        var bob = new User
        {
            UserName = "bob", Email = "bob@jp-marketplace.dev", EmailConfirmed = true,
            City = "Toamasina", PhoneNumber = "033 98 765 43"
        };
        // CreateAsync hashes the password and saves the user right away
        await userManager.CreateAsync(alice, DemoPassword);
        await userManager.CreateAsync(bob, DemoPassword);

        // Each demo user sells from one shop named after their user name (like the data migration does)
        var aliceShop = new Shop { OwnerId = alice.Id, Name = "alice", Slug = "alice", City = alice.City };
        var bobShop = new Shop { OwnerId = bob.Id, Name = "bob", Slug = "bob", City = bob.City };
        db.Shops.AddRange(aliceShop, bobShop);

        db.Items.AddRange(
            new Item
            {
                Title = "Robe d'été fleurie", Description = "Portée deux fois, comme neuve.",
                Price = 45000, Brand = "Zara", Size = "M", Condition = ItemCondition.VeryGood,
                Category = robes, Seller = alice, Shop = aliceShop,
                Photos = [new ItemPhoto { Url = "https://picsum.photos/seed/robe/600/800", Position = 0 }]
            },
            new Item
            {
                Title = "Veste en jean", Description = "Coupe classique, légère usure aux manches.",
                Price = 60000, Brand = "Levi's", Size = "L", Condition = ItemCondition.Good,
                Category = vestes, Seller = bob, Shop = bobShop,
                Photos = [new ItemPhoto { Url = "https://picsum.photos/seed/veste/600/800", Position = 0 }]
            },
            new Item
            {
                Title = "Air Max 90", Description = "Neuves dans la boîte, mauvaise taille.",
                Price = 250000, Brand = "Nike", Size = "43", Condition = ItemCondition.NewWithTags,
                Category = baskets, Seller = bob, Shop = bobShop
            });

        await db.SaveChangesAsync();
    }
}
