using System;
using System.Collections.Generic;
using System.Linq;
using Xrcade.Cabinets;
using Xrcade.GameState;

static class Program
{
    static int _failed, _passed;

    static int Main()
    {
        Rule2TimerAndMute();
        Rule3PlayerBackHysteresisAndCooldown();
        Rule4Blockers();
        Rule4ContinueImmediately();
        Rule5ContinueReasons();
        Rule5StopAndClose();
        Rule5FailedPauseRetries();
        PauseThatDidNotHappen();
        MultipleCabinetsAreIndependent();
        Console.WriteLine(_failed == 0 ? $"PASS  all pause plan checks ({_passed})" : $"FAIL  {_failed} of {_passed + _failed}");
        return _failed == 0 ? 0 : 1;
    }

    static PauseWorld World(bool enabled = true, double pauseAfter = 20, double reach = 6, bool inRoom = true,
        bool playLocked = false, bool closing = false, long room = 0) => new()
        {
            Enabled = enabled, PauseAfterSeconds = pauseAfter, HearingDistance = reach, InRoom = inRoom,
            PlayLocked = playLocked, Closing = closing, RoomGeneration = room,
        };

    static PauseCabinet Cabinet(string id = "cab", int pid = 1234, string program = "test.exe", bool canPause = true,
        double? distance = 10, bool? audible = false, double age = 120, GamePhase phase = GamePhase.Attract,
        bool otherPlayer = false, bool otherNear = false, bool linked = false, bool claimed = false,
        bool soundShared = false, bool spectator = false, bool startMenu = false) => new()
        {
            Cabinet = id, ProcessId = pid, Program = program, CanPause = canPause, Distance = distance,
            Audible = audible, ProcessAgeSeconds = age, Phase = phase, AnotherPlayerUsesWatchesOrSees = otherPlayer,
            AnotherPlayerAtCabinet = otherNear, Linked = linked, Claimed = claimed, SoundShared = soundShared,
            SpectatorShows = spectator, StartMenuOpen = startMenu,
        };

    static IReadOnlyList<PauseStep> Tick(PausePlan plan, double now, PauseWorld world, params PauseCabinet[] cabinets) =>
        plan.Update(now, world, cabinets);

    static PauseStep PauseSeed(PausePlan plan, PauseCabinet cabinet, PauseWorld world, double pauseAfter = 20)
    {
        Tick(plan, 0, world, cabinet);
        IReadOnlyList<PauseStep> steps = Tick(plan, pauseAfter, world, cabinet);
        return steps.FirstOrDefault(s => s.Pause);
    }

    static void Rule2TimerAndMute()
    {
        var plan = new PausePlan();
        Check(Tick(plan, 0, World(enabled: false), Cabinet()).Count == 0, "off: no pause");
        Check(Tick(plan, 100, World(enabled: false), Cabinet()).Count(s => s.Pause) == 0, "off: stays running after 100 s");

        plan = new PausePlan();
        Tick(plan, 0, World(), Cabinet(distance: 10, audible: false));
        Check(Tick(plan, 19.9, World(), Cabinet(distance: 10, audible: false)).Count(s => s.Pause) == 0, "timer: 19.9 s is not enough");
        PauseStep pause = Tick(plan, 20, World(), Cabinet(distance: 10, audible: false)).FirstOrDefault(s => s.Pause);
        Check(pause != null && pause.Reason == PauseReason.WalkedAway, "timer: pauses at 20 s");

        // The mute switch and sound mode are not inputs: the distance-derived audible flag decides.
        plan = new PausePlan();
        Tick(plan, 0, World(), Cabinet(distance: 10, audible: false));
        Check(Tick(plan, 20, World(), Cabinet(distance: 10, audible: false)).Any(s => s.Pause),
            "sound off or muted: distance still pauses");
        plan = new PausePlan();
        Tick(plan, 0, World(), Cabinet(distance: 10, audible: true));
        Check(Tick(plan, 100, World(), Cabinet(distance: 10, audible: true)).Count == 0, "audible: never pauses");
    }

    static void Rule3PlayerBackHysteresisAndCooldown()
    {
        var plan = new PausePlan();
        PauseStep pause = PauseSeed(plan, Cabinet(distance: 10, audible: false), World());
        Check(pause != null && plan.IsPaused("cab"), "rule 3 seed pause");
        Check(plan.AnyPaused, "AnyPaused is true while a cabinet is paused");
        Check(Tick(plan, 20.1, World(), Cabinet(distance: 7.0, audible: false)).Count == 0,
            "rule 3: exactly reach + 1 m is not closer, stays paused");
        PauseStep back = Tick(plan, 20.2, World(), Cabinet(distance: 6.99, audible: false)).FirstOrDefault();
        Check(back != null && !back.Pause && back.Reason == PauseReason.PlayerBack,
            "rule 3: closer than reach + 1 m continues at once");
        Check(!plan.AnyPaused, "AnyPaused is false after continuing");

        plan = new PausePlan();
        Tick(plan, 0, World(), Cabinet(distance: 6.5, audible: false));
        Check(Tick(plan, 100, World(), Cabinet(distance: 6.5, audible: false)).Count == 0,
            "hysteresis: standing in reach..reach+1 m does not pause");

        plan = new PausePlan();
        PauseStep first = PauseSeed(plan, Cabinet(distance: 10, audible: false), World(pauseAfter: 5), 5);
        Check(first != null, "cooldown seed pause");
        Tick(plan, 5.1, World(pauseAfter: 5), Cabinet(distance: 6.5, audible: false));
        Tick(plan, 5.2, World(pauseAfter: 5), Cabinet(distance: 10, audible: false));
        Check(Tick(plan, 10.2, World(pauseAfter: 5), Cabinet(distance: 10, audible: false)).Count(s => s.Pause) == 0,
            "cooldown: no second pause before 10 s");
        Check(Tick(plan, 15.0, World(pauseAfter: 5), Cabinet(distance: 10, audible: false)).Any(s => s.Pause),
            "cooldown: second pause after 10 s");
    }

    static void Rule4Blockers()
    {
        var cases = new (string Name, PauseWorld World, PauseCabinet Cabinet)[]
        {
            ("another player uses/watches/sees", World(), Cabinet(otherPlayer: true)),
            ("another player near", World(), Cabinet(otherNear: true)),
            ("linked", World(), Cabinet(linked: true)),
            ("claimed", World(), Cabinet(claimed: true)),
            ("sound shared", World(), Cabinet(soundShared: true)),
            ("start screen", World(inRoom: false), Cabinet()),
            ("play lock", World(playLocked: true), Cabinet()),
            ("just started", World(), Cabinet(age: 59.9)),
            ("Starting phase", World(), Cabinet(phase: GamePhase.Starting)),
            ("spectator shows cabinet", World(), Cabinet(spectator: true)),
            ("unknown age", World(), Cabinet(age: -1)),
            ("unknown sound", World(), Cabinet(audible: null)),
            ("unknown distance", World(), Cabinet(distance: null)),
            ("can pause false", World(), Cabinet(canPause: false)),
            ("start menu open", World(), Cabinet(startMenu: true)),
        };
        foreach (var item in cases)
        {
            var plan = new PausePlan();
            Tick(plan, 0, item.World, item.Cabinet);
            Check(Tick(plan, 100, item.World, item.Cabinet).Count(s => s.Pause) == 0, $"rule 4: {item.Name} blocks pause");
        }

        // A 60 s old game is old enough.
        var ready = new PausePlan();
        Tick(ready, 0, World(), Cabinet(age: 60));
        Check(Tick(ready, 20, World(), Cabinet(age: 60)).Any(s => s.Pause), "rule 4: 60 s is old enough");

        // Most games have no profile, or their cabinet no state node: the age alone decides then.
        foreach (GamePhase phase in new[] { GamePhase.Unknown, GamePhase.NotRunning })
        {
            var plan = new PausePlan();
            Tick(plan, 0, World(), Cabinet(phase: phase));
            Check(Tick(plan, 20, World(), Cabinet(phase: phase)).Any(s => s.Pause), $"rule 4: phase {phase} does not block");
        }
    }

    static void Rule4ContinueImmediately()
    {
        var cases = new (string Name, PauseWorld World, PauseCabinet Cabinet, PauseReason Reason)[]
        {
            ("another player", World(), Cabinet(otherPlayer: true), PauseReason.OtherPlayer),
            ("near player", World(), Cabinet(otherNear: true), PauseReason.OtherPlayerNear),
            ("linked", World(), Cabinet(linked: true), PauseReason.Linked),
            ("claimed", World(), Cabinet(claimed: true), PauseReason.Claimed),
            ("sound shared", World(), Cabinet(soundShared: true), PauseReason.SoundShared),
            ("start screen", World(inRoom: false), Cabinet(), PauseReason.StartScreen),
            ("play lock", World(playLocked: true), Cabinet(), PauseReason.PlayLocked),
            ("just started", World(), Cabinet(age: 10), PauseReason.JustStarted),
            ("starting", World(), Cabinet(phase: GamePhase.Starting), PauseReason.Starting),
            ("spectator", World(), Cabinet(spectator: true), PauseReason.Spectator),
        };
        foreach (var item in cases)
        {
            var plan = new PausePlan();
            PauseSeed(plan, Cabinet(distance: 10, audible: false), World());
            PauseStep step = Tick(plan, 20.1, item.World, item.Cabinet).FirstOrDefault();
            Check(step != null && !step.Pause && step.Reason == item.Reason,
                $"rule 4: {item.Name} continues at once ({step?.Reason})");
        }
    }

    static void Rule5ContinueReasons()
    {
        var cases = new (string Name, Func<PausePlan, IReadOnlyList<PauseStep>> Run, PauseReason Reason)[]
        {
            ("setting off", plan => Tick(plan, 20.1, World(enabled: false), Cabinet()), PauseReason.SettingOff),
            ("cabinet removed", plan => Tick(plan, 20.1, World()), PauseReason.CabinetRemoved),
            ("room changed", plan => Tick(plan, 20.1, World(room: 1), Cabinet()), PauseReason.RoomChanged),
            ("program changed", plan => Tick(plan, 20.1, World(), Cabinet(program: "other.exe")), PauseReason.ProgramChanged),
            ("pid changed", plan => Tick(plan, 20.1, World(), Cabinet(pid: 5678, program: "test.exe")), PauseReason.ProgramChanged),
            ("start menu opened", plan => Tick(plan, 20.1, World(), Cabinet(startMenu: true)), PauseReason.StartMenuOpen),
            ("game ended", plan => Tick(plan, 20.1, World(), Cabinet(pid: 0)), PauseReason.GameEnded),
        };
        foreach (var item in cases)
        {
            var plan = new PausePlan();
            PauseSeed(plan, Cabinet(distance: 10, audible: false), World());
            IReadOnlyList<PauseStep> steps = item.Run(plan);
            Check(steps.Any(s => !s.Pause && s.Reason == item.Reason) && !plan.IsPaused("cab"),
                $"rule 5: {item.Name} continues ({item.Reason})");
        }
    }

    static void Rule5StopAndClose()
    {
        var plan = new PausePlan();
        PauseSeed(plan, Cabinet(distance: 10, audible: false), World());
        PauseStep stop = plan.ForceContinue("cab", 20.1, PauseReason.StoppingGame);
        Check(stop != null && !stop.Pause && stop.Reason == PauseReason.StoppingGame && !plan.IsPaused("cab"),
            "rule 5: stopping continues first");

        plan = new PausePlan();
        PauseSeed(plan, Cabinet(distance: 10, audible: false), World());
        PauseStep closing = Tick(plan, 20.1, World(closing: true), Cabinet()).FirstOrDefault();
        Check(closing != null && closing.Reason == PauseReason.XRCadeClosing && !plan.IsPaused("cab"),
            "rule 5: closing continues at once");

        plan = new PausePlan();
        PauseSeed(plan, Cabinet(distance: 10, audible: false), World());
        IReadOnlyList<PauseStep> closed = plan.Close(20.1);
        Check(closed.Count == 1 && closed[0].Reason == PauseReason.XRCadeClosing && !plan.IsPaused("cab"),
            "rule 5: Close continues every paused game");
    }

    static void PauseThatDidNotHappen()
    {
        var plan = new PausePlan();
        Tick(plan, 0, World(), Cabinet());
        Check(Tick(plan, 20, World(), Cabinet()).Any(s => s.Pause), "unconfirmed: paused");
        Check(!plan.ReportNotPaused("cab", 22) && plan.IsPaused("cab"), "unconfirmed: the process layer gets time");
        Check(plan.ReportNotPaused("cab", 25) && !plan.IsPaused("cab"), "unconfirmed: the pause counts as failed");
        Check(!plan.ReportNotPaused("cab", 26), "unconfirmed: reported once");
        Tick(plan, 26, World(), Cabinet());
        Check(Tick(plan, 46, World(), Cabinet()).Any(s => s.Pause), "unconfirmed: tried again");
    }

    static void Rule5FailedPauseRetries()
    {
        var plan = new PausePlan();
        PauseSeed(plan, Cabinet(distance: 10, audible: false), World(pauseAfter: 5), 5);
        plan.AcknowledgeFailedPause("cab", 5);
        Check(!plan.IsPaused("cab"), "failed pause is not remembered as paused");
        Tick(plan, 5.1, World(pauseAfter: 5), Cabinet(distance: 10, audible: false));
        Check(Tick(plan, 14.9, World(pauseAfter: 5), Cabinet(distance: 10, audible: false)).Count == 0,
            "failed pause waits before retrying");
        Check(Tick(plan, 15.0, World(pauseAfter: 5), Cabinet(distance: 10, audible: false)).Any(s => s.Pause),
            "failed pause retries after cooldown and timer");
    }

    static void MultipleCabinetsAreIndependent()
    {
        var plan = new PausePlan();
        Tick(plan, 0, World(), Cabinet("near", distance: 2, audible: true), Cabinet("far", distance: 10, audible: false));
        IReadOnlyList<PauseStep> steps = Tick(plan, 20, World(),
            Cabinet("near", distance: 2, audible: true), Cabinet("far", distance: 10, audible: false));
        Check(steps.Count == 1 && steps[0].Cabinet == "far" && steps[0].Pause && plan.IsPaused("far") && !plan.IsPaused("near"),
            "independent cabinet timers and states");
    }

    static void Check(bool ok, string what)
    {
        if (ok) _passed++;
        else
        {
            _failed++;
            Console.WriteLine("FAIL  " + what);
        }
    }
}
