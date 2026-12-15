using JP.Api.Services;

namespace JP.Api.UnitTests.Services;

/// <summary>Slug rules: 3 to 40 characters, lowercase letters, digits and single dashes, minus reserved words.</summary>
public class ShopSlugTests
{
    // ---------- Validate ----------

    [Theory]
    [InlineData("mialy")]
    [InlineData("boutique-de-mialy")]
    [InlineData("shop2")]
    [InlineData("2024")]
    [InlineData("a-b")]          // 3 characters: the minimum
    [InlineData("admin-2")]      // a reserved word with a suffix is a different slug
    public void Validate_AcceptableSlug_ReturnsNull(string slug)
    {
        Assert.Null(ShopSlug.Validate(slug));
    }

    [Fact]
    public void Validate_FortyCharacters_IsAccepted()
    {
        Assert.Null(ShopSlug.Validate(new string('a', 40)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ab")]                 // too short
    [InlineData("Mialy")]              // uppercase
    [InlineData("mialy shop")]         // space
    [InlineData("-mialy")]             // dash at the start
    [InlineData("mialy-")]             // dash at the end
    [InlineData("mia--ly")]            // double dash
    [InlineData("mia_ly")]             // underscore
    [InlineData("mélanie")]            // accent
    [InlineData("mialy\n")]            // trailing newline: this is why the regex ends with \z
    public void Validate_BadFormat_ReturnsInvalid(string? slug)
    {
        Assert.Equal(SlugProblem.Invalid, ShopSlug.Validate(slug));
    }

    [Fact]
    public void Validate_FortyOneCharacters_ReturnsInvalid()
    {
        Assert.Equal(SlugProblem.Invalid, ShopSlug.Validate(new string('a', 41)));
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("api")]
    [InlineData("compte")]
    [InlineData("vendre")]
    [InlineData("catalogue")]
    [InlineData("connexion")]
    [InlineData("inscription")]
    [InlineData("aide")]
    [InlineData("slug-available")]
    public void Validate_ReservedWord_ReturnsReserved(string slug)
    {
        Assert.Equal(SlugProblem.Reserved, ShopSlug.Validate(slug));
    }

    [Fact]
    public void Validate_ReservedWordInUppercase_ReturnsInvalid()
    {
        // The format is checked first: "Admin" is refused for its capital, not for being reserved
        Assert.Equal(SlugProblem.Invalid, ShopSlug.Validate("Admin"));
    }

    // ---------- FromName ----------

    [Theory]
    [InlineData("Mialy", "mialy")]
    [InlineData("Boutique de Mialy", "boutique-de-mialy")]
    [InlineData("Éléonore & Fils", "eleonore-fils")]          // accents dropped, "&" becomes a dash
    [InlineData("  --Hello__World--  ", "hello-world")]       // trimmed, symbols collapsed to one dash
    [InlineData("L'atelier de Zoé", "l-atelier-de-zoe")]
    [InlineData("Cœur d'Or", "coeur-d-or")]                   // ligature spelled out
    [InlineData("Çà et là", "ca-et-la")]
    [InlineData("Shop 2024", "shop-2024")]
    public void FromName_BuildsAReadableSlug(string name, string expected)
    {
        Assert.Equal(expected, ShopSlug.FromName(name));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("!!!")]
    [InlineData("日本")] // no Latin letter at all
    public void FromName_NothingUsable_ReturnsEmpty(string name)
    {
        Assert.Equal("", ShopSlug.FromName(name));
    }

    [Fact]
    public void FromName_LongName_IsCutToFortyCharacters()
    {
        var slug = ShopSlug.FromName(new string('a', 39) + " bbb"); // would be "aaa...a-bbb", 43 characters

        Assert.Equal(new string('a', 39), slug); // cut at 40 = "aaa...a-", then the dash is trimmed
        Assert.Null(ShopSlug.Validate(slug));
    }

    [Theory]
    [InlineData("Mialy")]
    [InlineData("Éléonore & Fils")]
    [InlineData("Cœur d'Or")]
    public void FromName_ResultOfARealName_IsAcceptedByValidate(string name)
    {
        Assert.Null(ShopSlug.Validate(ShopSlug.FromName(name)));
    }

    [Fact]
    public void FromName_ReservedWord_IsStillReserved()
    {
        // The proposal does not hide reserved words: the caller has to validate and add a suffix
        Assert.Equal(SlugProblem.Reserved, ShopSlug.Validate(ShopSlug.FromName("Admin")));
    }

    // ---------- WithSuffix / FirstFree ----------

    [Theory]
    [InlineData("mialy", 2, "mialy-2")]
    [InlineData("mialy", 10, "mialy-10")]
    public void WithSuffix_AppendsTheNumber(string slug, int number, string expected)
    {
        Assert.Equal(expected, ShopSlug.WithSuffix(slug, number));
    }

    [Fact]
    public void WithSuffix_OnAFortyCharacterSlug_CutsTheBaseToKeepTheLimit()
    {
        var result = ShopSlug.WithSuffix(new string('a', 40), 12);

        Assert.Equal(40, result.Length);
        Assert.EndsWith("-12", result);
        Assert.Null(ShopSlug.Validate(result));
    }

    [Fact]
    public void WithSuffix_DoesNotLeaveADoubleDashWhenCuttingAfterADash()
    {
        // 38 letters + "-b": cutting to make room for "-2" would end on the dash
        var result = ShopSlug.WithSuffix(new string('a', 37) + "-bcd", 2);

        Assert.DoesNotContain("--", result);
        Assert.Null(ShopSlug.Validate(result));
    }

    [Fact]
    public void FirstFree_FreeSlug_IsReturnedAsIs()
    {
        Assert.Equal("mialy", ShopSlug.FirstFree("mialy", new HashSet<string>()));
    }

    [Fact]
    public void FirstFree_TakenSlug_GetsTheFirstFreeSuffix()
    {
        var taken = new HashSet<string> { "mialy", "mialy-2" };

        Assert.Equal("mialy-3", ShopSlug.FirstFree("mialy", taken));
    }

    [Fact]
    public void FirstFree_ReservedWord_SkipsToTheSuffixedVersion()
    {
        Assert.Equal("admin-2", ShopSlug.FirstFree("admin", new HashSet<string>()));
    }

    [Fact]
    public void FirstFree_TooShortBase_GetsASuffixThatMakesItLongEnough()
    {
        Assert.Equal("ab-2", ShopSlug.FirstFree("ab", new HashSet<string>()));
    }

    [Fact]
    public void FirstFree_NotASlug_Throws()
    {
        Assert.Throws<ArgumentException>(() => ShopSlug.FirstFree("Not A Slug", new HashSet<string>()));
    }
}
