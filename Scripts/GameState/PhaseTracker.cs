using System.Collections.Generic;

namespace Xrcade.GameState;

/// <summary>Applies a <see cref="GameProfile"/> to the signals of one game run.</summary>
public sealed class PhaseTracker
{
    private readonly GameProfile _profile;
    private readonly Dictionary<string, object> _detail = new();
    private GamePhase? _matched;

    public PhaseTracker(GameProfile profile) => _profile = profile;

    /// <summary>Text, or a whole number (long) for a "count".</summary>
    public IReadOnlyDictionary<string, object> Detail => _detail;

    /// <summary>
    /// The phase after the signals so far. Until a rule names one, a game younger than
    /// "starting_seconds" is starting; after that the answer is Unknown rather than a guess.
    /// </summary>
    public GamePhase PhaseAt(double gameAgeSeconds) =>
        _matched ?? (gameAgeSeconds < _profile.StartingSeconds ? GamePhase.Starting : GamePhase.Unknown);

    /// <summary>
    /// Rules are tried in order. Of the rules with a phase only the first match counts; rules without
    /// one all apply. "when" looks at the phase before this signal.
    /// </summary>
    /// <returns>True when a rule matched.</returns>
    public bool Feed(GameSignal signal)
    {
        var before = _matched ?? GamePhase.Unknown;
        bool any = false, phaseTaken = false;
        foreach (var rule in _profile.Rules)
        {
            if (rule.Signal != signal.Kind || rule.Phase != null && phaseTaken || !Allows(rule, before))
                continue;
            var match = rule.Match.Match(signal.Text);
            if (!match.Success)
                continue;
            any = true;
            foreach (string key in rule.Clear)
                _detail.Remove(key);
            foreach (string name in rule.Match.GetGroupNames())
            {
                if (name != "0")
                    _detail[name] = match.Groups[name].Value;
            }
            foreach (var (key, value) in rule.Detail)
                _detail[key] = value;
            if (rule.Count != null)
                _detail[rule.Count] = (_detail.GetValueOrDefault(rule.Count) as long? ?? 0) + 1;
            if (rule.Phase != null)
            {
                _matched = rule.Phase;
                phaseTaken = true;
            }
        }
        return any;
    }

    private static bool Allows(GameProfile.Rule rule, GamePhase phase)
    {
        if (rule.When.Count == 0)
            return true;
        foreach (var allowed in rule.When)
        {
            if (allowed == phase)
                return true;
        }
        return false;
    }
}
