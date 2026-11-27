using MariesWonderland.Data;

namespace MariesWonderland.Tests.Data;

public class ShiftableTimeProviderTests
{
    [Fact]
    public void GetUtcNow_IsTheSystemTimePlusTheShift()
    {
        ShiftableTimeProvider clock = new() { Shift = TimeSpan.FromDays(1) };

        TimeSpan ahead = clock.GetUtcNow() - DateTimeOffset.UtcNow;

        Assert.InRange(ahead, TimeSpan.FromDays(1) - TimeSpan.FromSeconds(5), TimeSpan.FromDays(1) + TimeSpan.FromSeconds(5));
    }
}
