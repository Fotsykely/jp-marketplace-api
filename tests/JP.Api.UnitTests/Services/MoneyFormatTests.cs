using JP.Api.Services.Mailing;

namespace JP.Api.UnitTests.Services;

public class MoneyFormatTests
{
    private const string Nnbsp = " "; // groups of three figures
    private const string Nbsp = " ";  // before the currency

    [Theory]
    [InlineData(0, "0")]
    [InlineData(40, "40")]
    [InlineData(999, "999")]
    [InlineData(1_000, "1" + Nnbsp + "000")]
    [InlineData(50_000, "50" + Nnbsp + "000")]
    [InlineData(1_234_567, "1" + Nnbsp + "234" + Nnbsp + "567")]
    public void Ariary_IsAWholeNumberWithGroupsOfThree_AndAr(decimal amount, string expectedFigures) =>
        Assert.Equal($"{expectedFigures}{Nbsp}Ar", MoneyFormat.Format(amount, "mga"));

    [Fact]
    public void Ariary_IgnoresAnyCents_BecauseThereIsNoSubunitInPractice() =>
        Assert.Equal($"12{Nbsp}Ar", MoneyFormat.Format(12.4m, "mga"));

    [Theory]
    [InlineData(12, "12")]
    [InlineData(12.5, "12,50")]
    [InlineData(1234.99, "1" + Nnbsp + "234,99")]
    public void Euro_ShowsCentsOnlyWhenThereAreSome_WithAFrenchComma(decimal amount, string expectedFigures) =>
        Assert.Equal($"{expectedFigures}{Nbsp}€", MoneyFormat.Format(amount, "eur"));

    [Fact]
    public void Dollar_UsesItsSign() =>
        Assert.Equal($"9,99{Nbsp}$", MoneyFormat.Format(9.99m, "usd"));

    [Fact]
    public void AnyOtherCurrency_UsesItsIsoCode() =>
        Assert.Equal($"1{Nnbsp}000{Nbsp}CHF", MoneyFormat.Format(1000m, "chf"));

    [Theory]
    [InlineData("mga")]
    [InlineData("MGA")]
    [InlineData("  Mga ")]
    public void TheCurrencyCode_IsReadWhateverItsCaseOrSpacing(string code) =>
        Assert.EndsWith($"{Nbsp}Ar", MoneyFormat.Format(10m, code));

    [Fact]
    public void TheOutput_DoesNotDependOnTheCultureOfTheMachine()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
            var invariant = MoneyFormat.Format(1_234.5m, "eur");
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("en-US");
            var american = MoneyFormat.Format(1_234.5m, "eur");

            Assert.Equal(invariant, american);
            Assert.Equal($"1{Nnbsp}234,50{Nbsp}€", american);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }
}
