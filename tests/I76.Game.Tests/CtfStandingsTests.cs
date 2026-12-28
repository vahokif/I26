using I76.Game.Shell;
using I76.Sim.Missions;
using Xunit;

namespace I76.Game.Tests;

/// <summary>
/// STANDINGS heads a capture the flag game's teams with the game's own colours (1 Red Dawn ... 4 Black Plague), as CHOOSE A TEAM
/// names them; a team combat game keeps team play's eight. Before, a CTF game's standings named its teams Grey Hounds and Puce Panthers.
/// </summary>
public class CtfStandingsTests
{
    [Fact]
    public void CaptureTheFlagStandingsNameTheGamesOwnTeams()
    {
        Assert.Equal(["Red Dawn", "Gang Green", "Purple Reign", "Black Plague"], Enumerable.Range(1, 4).Select(t => StandingsScreen.TeamHeader(MeleeKind.Ctf, t)));
        Assert.Equal("", StandingsScreen.TeamHeader(MeleeKind.Ctf, 5));
        Assert.Equal(["Grey Hounds", "Puce Panthers", "Men In Black"], new[] { 1, 2, 8 }.Select(t => StandingsScreen.TeamHeader(MeleeKind.Combat, t)));
        Assert.Equal("", StandingsScreen.TeamHeader(MeleeKind.Combat, 0));
    }
}
