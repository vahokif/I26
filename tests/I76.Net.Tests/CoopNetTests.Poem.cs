using I76.Net;
using I76.Sim.Missions;
using Xunit;

namespace I76.Net.Tests;

public partial class CoopNetTests
{
    /// <summary>
    /// The poetry key in co-op (the port's): a seat's request goes to the server, which deals from the mission's deck by the
    /// original's rules (the CB quiet); every client plays the same request, poem and sign-off, the request the asker's own line
    /// for the asker (the handset up) and over the radio for the others. A press while the radio is busy asks for nothing.
    /// </summary>
    [Fact]
    public void ASeatsPoemIsDealtByTheServerAndHeardByEveryone()
    {
        if (InstallFor("i76") is not { } install) return;
        using var g = Start(install, "t01");
        var ann = g.Join("Ann");
        var bob = g.Join("Bob");
        int bobSeat = bob.Client.Accept!.Coop!.Seat;
        Assert.NotEqual(0, bobSeat);
        var lines = g.Players.ToDictionary(p => p, _ => new List<CbRadio.Line>());
        foreach (var p in g.Players) p.Script!.Cb.Started += l => lines[p].Add(l);
        var serverLines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var serverPoem = new System.Collections.Concurrent.ConcurrentQueue<string>();
        g.Server.Invoke(h => h.Setup.Script!.Host.Cb.Started += l => { serverLines.Enqueue(l.Name); if (l.Poem) serverPoem.Enqueue(l.Name); });

        // the opening chatter holds the radio: Bob's press asks for nothing
        Assert.True(g.Wait(() => g.Server.Invoke(h => !h.Setup.Script!.Host.Cb.Empty), 10000), "the mission said nothing");
        bob.Poem = true;
        g.Wait(() => false, 400);
        Assert.DoesNotContain(Poetry.RequestLine, serverLines);

        // with the radio quiet (cut here), his press goes on the air; the script may cut in, so a few tries
        bool asked = false;
        for (int i = 0; i < 10 && !asked; i++)
        {
            g.Server.Invoke(h => h.Setup.Script!.Host.Cb.Kill());
            bob.Poem = true;
            asked = g.Wait(() => serverLines.Contains(Poetry.RequestLine), 600);
        }
        Assert.True(asked, "Bob's poem never went on the air");
        var queue = g.Server.Invoke(h => h.Setup.Script!.Host.Cb.Queue.Select(l => (l.Name, l.Speaker, l.Poem)).ToList());
        output.WriteLine("server: " + string.Join(", ", queue.Select(q => q.Name)));
        Assert.True(queue.Count >= 3 && queue[0].Name == Poetry.RequestLine && queue[1].Name.StartsWith("POSTA") && queue[2].Name.StartsWith("GDSGC4"));
        var bobEntity = g.Server.Invoke(h => h.Setup.Script!.Host.Coop!.Seats[bobSeat].Entity);
        Assert.Same(bobEntity, queue[0].Speaker);
        Assert.Same(bobEntity, queue[2].Speaker);
        Assert.All(queue.Take(3), q => Assert.True(q.Poem));
        string poem = queue[1].Name, signOff = queue[2].Name;

        // the request, on every client: Bob's own (dry, his handset), Ann's over the radio from nobody of hers
        Assert.True(g.Wait(() => g.Players.All(p => lines[p].Any(l => l.Name == Poetry.RequestLine))), "a client did not hear the request");
        var bobReq = lines[bob].Single(l => l.Name == Poetry.RequestLine);
        var annReq = lines[ann].Single(l => l.Name == Poetry.RequestLine);
        Assert.False(bobReq.OverRadio);
        Assert.Same(bob.Script!.Player, bobReq.Speaker);
        Assert.True(annReq.OverRadio);
        Assert.Null(annReq.Speaker);
        Assert.All(g.Players, p => Assert.Contains(p.News.OfType<RadioEvent>(), r => r.Sound == Poetry.RequestLine && r.Speaker == RadioEvent.Seat(bobSeat)));

        // Ann's press while the poem holds the radio asks for nothing
        ann.Poem = true;
        // then the poem and the sign-off, the same on every client, as they are (the sign-off Bob's own line again). The script may
        // cut in (a line of priority 4 or less flushes the poem's): every client hears what the server put on the air
        Assert.True(g.Wait(() => !g.Server.Invoke(h => h.Setup.Script!.Host.Cb.Queue.Any(l => l.Poem)), 60000), "the poem never ended");
        var aired = serverPoem.ToList();
        output.WriteLine("server's poem lines: " + string.Join(", ", aired));
        Assert.Equal(Poetry.RequestLine, aired[0]);
        Assert.True(g.Wait(() => g.Players.All(p => lines[p].Count(l => aired.Contains(l.Name)) >= aired.Count), 5000), "a client missed a line");
        foreach (var p in g.Players)
        {
            var heard = lines[p].Select(l => l.Name).Where(aired.Contains).ToList();
            output.WriteLine($"{p.Name}: {string.Join(", ", lines[p].Select(l => l.Name))}");
            Assert.Equal(aired, heard);
            Assert.All(lines[p].Where(l => l.Name == poem || l.Name == signOff), l => Assert.False(l.OverRadio));
        }
        if (aired.Contains(signOff))
        {
            Assert.Same(bob.Script!.Player, lines[bob].Single(l => l.Name == signOff).Speaker);
            Assert.Null(lines[ann].Single(l => l.Name == signOff).Speaker);
        }
        Assert.Equal(1, serverLines.Count(n => n == Poetry.RequestLine));
    }
}
