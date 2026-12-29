using I76.Formats.Input;
using Xunit;

namespace I76.Formats.Tests;

public class ClickQueueTests
{
    /// <summary>#291: a click acts where the button went down, and two in one slow frame are two.</summary>
    [Fact]
    public void ClicksComeOneAFrameWhereTheyWereMade()
    {
        var q = new ClickQueue();
        Assert.Null(q.Take());
        q.Press(18, 155);
        q.Press(18, 262);
        Assert.Equal((18, 155), q.Take());
        Assert.Equal((18, 262), q.Take());
        Assert.Null(q.Take());
    }

    [Fact]
    public void AStallDoesNotPileUpClicksAndAnotherScreenDropsThem()
    {
        var q = new ClickQueue();
        for (int i = 0; i < 20; i++) q.Press(i, i);
        int n = 0;
        while (q.Take() is not null) n++;
        Assert.Equal(ClickQueue.Most, n);
        q.Press(1, 1);
        q.Clear();
        Assert.Null(q.Take());
    }
}
