using JP.Api.Services.Mailing;

namespace JP.Api.UnitTests.Services;

public class EmailRetryDelayTests
{
    private static readonly TimeSpan OneMinute = TimeSpan.FromMinutes(1);

    [Theory]
    [InlineData(1, 1)]   // after the first failure: the base delay
    [InlineData(2, 2)]   // then twice more each time
    [InlineData(3, 4)]
    [InlineData(4, 8)]
    [InlineData(5, 16)]
    public void RetryDelay_DoublesAfterEachFailure(int attempts, int expectedMinutes)
    {
        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), EmailOutboxProcessor.RetryDelay(attempts, OneMinute));
    }

    [Theory]
    [InlineData(7)]
    [InlineData(30)]
    [InlineData(500)]
    public void RetryDelay_NeverExceedsOneHour(int attempts)
    {
        Assert.Equal(TimeSpan.FromHours(1), EmailOutboxProcessor.RetryDelay(attempts, OneMinute));
    }

    [Fact]
    public void RetryDelay_WithAHugeBaseDelay_IsStillCappedAndDoesNotOverflow()
    {
        Assert.Equal(TimeSpan.FromHours(1), EmailOutboxProcessor.RetryDelay(20, TimeSpan.FromDays(3650)));
    }

    [Fact]
    public void RetryDelay_WithNoBaseDelay_IsZero()
    {
        Assert.Equal(TimeSpan.Zero, EmailOutboxProcessor.RetryDelay(3, TimeSpan.Zero));
    }

    [Fact]
    public void RetryDelay_BeforeAnyFailure_IsTheBaseDelay()
    {
        Assert.Equal(OneMinute, EmailOutboxProcessor.RetryDelay(0, OneMinute));
    }
}
