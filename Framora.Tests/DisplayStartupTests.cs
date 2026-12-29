using Framora.Utilities;
using Xunit;

namespace Framora.Tests;

public class DisplayStartupTests
{
    [Fact]
    public void DisplayClockRetriesOnlyTransientFailuresAndNeverWaitsIndefinitely()
    {
        var pauses = new List<int>();
        Assert.Equal(0, MacDisplayClock.Check(() => 0, pauses.Add));
        Assert.Equal(-1, MacDisplayClock.Check(() => -1, pauses.Add));
        Assert.Empty(pauses);
        int tries = 0;
        Assert.Equal(0, MacDisplayClock.Check(() => ++tries == 4 ? 0 : -6661, pauses.Add));
        Assert.Equal([100, 200, 400], pauses);
        pauses.Clear();
        Assert.Equal(-6661, MacDisplayClock.Check(() => -6661, pauses.Add));
        Assert.InRange(pauses.Sum(), 1000, 8000);
    }
}
