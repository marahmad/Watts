using WrenoneWatts.Helpers;

namespace WrenoneWatts.Tests;

public class SmoothingHelperTests
{
    [Fact]
    public void FirstSample_ReturnsRawValue()
    {
        var smoother = new SmoothingHelper(0.3);
        double result = smoother.Smooth(50.0);
        Assert.Equal(50.0, result);
    }

    [Fact]
    public void SecondSample_FollowsEmaFormula()
    {
        var smoother = new SmoothingHelper(0.3);
        smoother.Smooth(50.0);
        double second = smoother.Smooth(100.0);

        // Expected = 0.3 * 100 + 0.7 * 50 = 30 + 35 = 65.0
        Assert.Equal(65.0, second, precision: 4);
    }

    [Fact]
    public void SteadyState_ConvergesToConstant()
    {
        var smoother = new SmoothingHelper(0.3);
        double result = 0;
        for (int i = 0; i < 50; i++)
        {
            result = smoother.Smooth(75.0);
        }

        Assert.Equal(75.0, result, precision: 2);
    }

    [Fact]
    public void StaticCalculateEma_ComputesCorrectly()
    {
        double ema = SmoothingHelper.CalculateEma(80.0, 40.0, 0.5);
        Assert.Equal(60.0, ema);
    }

    [Fact]
    public void InvalidAlpha_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SmoothingHelper(0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SmoothingHelper(-0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SmoothingHelper(1.5));
    }

    [Fact]
    public void Reset_ClearsPreviousState()
    {
        var smoother = new SmoothingHelper(0.3);
        smoother.Smooth(100.0);
        smoother.Reset();

        double fresh = smoother.Smooth(20.0);
        Assert.Equal(20.0, fresh);
    }
}
