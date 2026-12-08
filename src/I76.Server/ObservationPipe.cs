namespace I76.Server;

public sealed record ObservationDelta(long? EffectsFrom, long? ContactsFrom);

/// <summary>
/// --observe-incremental: on the ordered stdout pipe a sample may leave out what the previous one already carried (the
/// models, the scenery, the effects and contacts seen). <see cref="Encode"/> writes those deltas, with a full sample every
/// baseline; <see cref="Decode"/> (the reader's side, fed every line in order) makes complete samples of them again.
/// A reader that lost a line waits for the next sample without <see cref="Observation.Delta"/>.
/// </summary>
public sealed class ObservationPipe
{
    private Observation? _previous;

    public Observation Encode(Observation sample, bool baseline)
    {
        var previous = _previous;
        _previous = sample;
        if (baseline || previous is null || previous.Round != sample.Round || previous.Arena != sample.Arena ||
            previous.Tick > sample.Tick || previous.VehicleTelemetryDisabled != sample.VehicleTelemetryDisabled)
            return sample;

        return sample with
        {
            Delta = new(sample.Effects?.FirstOrDefault()?.Id, sample.Contacts?.FirstOrDefault()?.Id),
            Models = sample.Models.Where(pair => !previous.Models.TryGetValue(pair.Key, out var old) ||
                old.Definition != pair.Value.Definition).ToDictionary(),
            Scenery = ReferenceEquals(sample.Scenery, previous.Scenery) ? null : sample.Scenery ?? [],
            Effects = NewEvents(sample.Effects, previous.Effects, e => e.Id),
            Contacts = NewEvents(sample.Contacts, previous.Contacts, e => e.Id)
        };
    }

    public Observation Decode(Observation sample)
    {
        if (sample.Delta is { } delta && _previous is { } previous)
        {
            foreach (var car in sample.Cars)
                if (previous.Models.TryGetValue(car.Model, out var model)) sample.Models.TryAdd(car.Model, model);
            sample = sample with
            {
                Delta = null,
                Scenery = sample.Scenery is null ? previous.Scenery : sample.Scenery.Length == 0 ? null : sample.Scenery,
                Effects = RestoreEvents(sample.Effects, previous.Effects, delta.EffectsFrom, e => e.Id),
                Contacts = RestoreEvents(sample.Contacts, previous.Contacts, delta.ContactsFrom, e => e.Id)
            };
        }
        return _previous = sample with { Delta = null };
    }

    private static T[]? NewEvents<T>(T[]? current, T[]? previous, Func<T, long> id)
    {
        if (current is null || current.Length == 0 || previous is not { Length: > 0 }) return current;
        var last = id(previous[^1]);
        return current.Where(e => id(e) > last).ToArray();
    }

    private static T[]? RestoreEvents<T>(T[]? added, T[]? previous, long? first, Func<T, long> id)
    {
        if (first is null || previous is not { Length: > 0 }) return added;
        var after = added is { Length: > 0 } ? id(added[0]) : long.MaxValue;
        return [.. previous.Where(e => id(e) >= first && id(e) < after), .. (added ?? [])];
    }
}
