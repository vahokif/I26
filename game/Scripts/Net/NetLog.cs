using Godot;
using I76.Formats.Diagnostics;

namespace I76.Game.Net;

/// <summary>The network's lines for the log, without players' names, addresses and chat (<see cref="LogPrivacy"/>): the log goes on public bug reports.</summary>
public static class NetLog
{
    public static void Print(string line) => GD.Print(LogPrivacy.Clean(line));
    public static void PrintErr(string line) => GD.PrintErr(LogPrivacy.Clean(line));

    /// <summary>What a player typed to join, for the log: an address as it is (Clean numbers it), a name of a host's own not at all.</summary>
    public static string Host(string host) => System.Net.IPAddress.TryParse(host, out _) || host == "localhost" ? host : "[host name]";
}
