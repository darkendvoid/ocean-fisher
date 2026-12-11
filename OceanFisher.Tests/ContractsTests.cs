using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests;

public class ContractsTests
{
    [Fact]
    public void BiteWindow_Contains_respects_bounds_and_slack()
    {
        var w = new BiteWindow(4f, 8f);
        Assert.True(w.Contains(6f, 0f));
        Assert.False(w.Contains(9f, 0f));
        Assert.True(w.Contains(9f, 1.5f));
        Assert.True(new BiteWindow(9f, null).Contains(30f, 0f));
    }
}
