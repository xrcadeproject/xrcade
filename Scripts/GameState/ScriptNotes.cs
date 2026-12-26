using System;
using System.Collections.Generic;
using System.Globalization;

namespace Xrcade.GameState;

/// <summary>Reads notes that are objects of a game's scripts, see <see cref="ScriptNoteSpec"/>.</summary>
public sealed class ScriptNotes : INoteSource
{
    private readonly ScriptNoteSpec _spec;
    private readonly ProcessMemory _memory;
    private readonly List<NoteList> _lists = new();
    private readonly AddressList[] _notes = { new(), new() };
    private MonoRuntime _runtime;
    private long _players, _time, _running;
    private float _now;

    // Offsets in a note, found once per class.
    private long _noteClass;
    private int _start, _end, _kind, _place, _area, _done;

    public ScriptNotes(ScriptNoteSpec spec, ProcessMemory memory)
    {
        _spec = spec;
        _memory = memory;
    }

    public IReadOnlyList<NoteList> Lists()
    {
        if (!Find() || _running != 0 && _memory.Read<byte>(_running) == 0)
            return null;
        _now = _memory.Read<float>(_time);
        _lists.Clear();
        var (players, count) = _runtime.Array(_memory.Pointer(_players));
        for (int i = 0; i < Math.Min(count, _notes.Length); i++)
        {
            long player = _memory.Pointer(players + 8L * i);
            long list = player == 0 ? 0 : _runtime.Follow(player, _spec.List);
            if (list == 0)
                continue;
            var (start, size) = _runtime.List(list);
            if (_notes[i].Read(_memory, start, size) is { Length: > 0 } notes)
                _lists.Add(new NoteList(i + 1, start, notes));
        }
        return _lists;
    }

    private bool Find()
    {
        if (_time != 0)
            return true;
        _runtime ??= MonoRuntime.Open(_memory);
        long type = _runtime?.FindClass(_spec.Assembly, _spec.Class) ?? 0;
        if (type == 0)
            return false;
        _players = _runtime.StaticField(type, _spec.Players);
        _running = _spec.Running == null ? 0 : _runtime.StaticField(type, _spec.Running);
        // Last: it says that everything is found.
        _time = _players == 0 || _spec.Running != null && _running == 0 ? 0 : _runtime.StaticField(type, _spec.Time);
        return _time != 0;
    }

    public bool TryLook(long note, out NoteView view)
    {
        view = default;
        if (note == 0 || !Resolve(_runtime.ClassOf(note)))
            return false;
        int kind = _memory.Read<int>(note + _kind);
        if (!_spec.Kinds.TryGetValue(kind, out var known))
            return false;
        string area = "";
        if (_area >= 0 && !_spec.Areas.TryGetValue(_memory.Read<int>(note + _area).ToString(CultureInfo.InvariantCulture), out area))
            return false;
        double start = _memory.Read<float>(note + _start) - _now;
        view = new NoteView(start, known.Kind == NoteKind.Hold ? _memory.Read<float>(note + _end) - _now : start, _memory.Read<byte>(note + _done) != 0,
            known.Kind, area, _memory.Read<int>(note + _place), 1, known.Type);
        return true;
    }

    private bool Resolve(long type)
    {
        if (type != 0 && type == _noteClass)
            return true;
        _start = _runtime.OffsetOf(type, _spec.Start);
        _end = _runtime.OffsetOf(type, _spec.End);
        _kind = _runtime.OffsetOf(type, _spec.Kind);
        _place = _runtime.OffsetOf(type, _spec.Place);
        _done = _runtime.OffsetOf(type, _spec.Done);
        _area = _spec.Area == null ? -1 : _runtime.OffsetOf(type, _spec.Area);
        if (_start < 0 || _end < 0 || _kind < 0 || _place < 0 || _done < 0 || _spec.Area != null && _area < 0)
            return false;
        _noteClass = type;
        return true;
    }
}
