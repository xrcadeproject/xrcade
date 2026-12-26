using System;
using System.Collections.Generic;

namespace Xrcade.GameState;

/// <summary>Reads notes that are objects of a compiled program, see <see cref="ObjectNoteSpec"/>.</summary>
public sealed class ObjectNotes : INoteSource
{
    private const int MaxObjects = 20_000, MaxParts = 500;
    private const int SearchMs = 250;

    private readonly ObjectNoteSpec _spec;
    private readonly ProcessMemory _memory;
    private readonly List<NoteList> _lists = new();
    private readonly List<(long Address, AddressList Notes)> _owners = new();
    private readonly AddressList _objects = new();
    private long _module, _nextSearch;

    public ObjectNotes(ObjectNoteSpec spec, ProcessMemory memory)
    {
        _spec = spec;
        _memory = memory;
    }

    public IReadOnlyList<NoteList> Lists()
    {
        if (_module == 0 && (_module = _memory.Module(_spec.Module).Start) == 0)
            return null;
        if (Environment.TickCount64 >= _nextSearch)
        {
            _nextSearch = Environment.TickCount64 + SearchMs;
            FindOwners();
        }
        _lists.Clear();
        foreach (var (owner, list) in _owners)
        {
            // The song may have ended since the search.
            if (IsOwner(owner) && ReadList(list, owner + _spec.List) is { Length: > 0 } notes)
                _lists.Add(new NoteList(1, owner, notes));
        }
        return _lists;
    }

    private bool IsOwner(long address) => _spec.Types.Contains(_memory.Pointer(address) - _module);

    private void FindOwners()
    {
        long at = _memory.Pointer(_module + _spec.Pointer);
        foreach (int offset in _spec.Path)
            at = _memory.Pointer(at + offset);
        var found = new List<(long, AddressList)>();
        foreach (long address in ReadList(_objects, at + _spec.Objects))
        {
            if (address != 0 && IsOwner(address))
                found.Add((address, _owners.Find(o => o.Address == address).Notes ?? new AddressList()));
        }
        _owners.Clear();
        _owners.AddRange(found);
    }

    private long[] ReadList(AddressList list, long at)
    {
        int count = _memory.Read<int>(at + 8);
        return list.Read(_memory, _memory.Pointer(at), count is > 0 and <= MaxObjects ? count : 0);
    }

    public bool TryLook(long note, out NoteView view)
    {
        view = default;
        if (note == 0)
            return false;
        int kind = _memory.Read<byte>(note + _spec.Kind);
        if (!_spec.Kinds.TryGetValue(kind, out var known) || TimeOf(note) is not { } start)
            return false;
        bool hold = known.Kind == NoteKind.Hold;
        bool done = !_spec.Waiting.Contains(_memory.Read<byte>(note + _spec.State));
        double end = start;
        double place = _memory.Read<byte>(note + _spec.Place), width = _memory.Read<byte>(note + _spec.Width);
        if (hold && !done && start <= NoteScan.EarlyMs)
            FollowHold(note, start, ref end, ref place, ref width);
        int first = (int)Math.Round(place);
        view = new NoteView(start, end, done, known.Kind, "", (first % _spec.Places + _spec.Places) % _spec.Places, (int)Math.Round(width), known.Type);
        return true;
    }

    // A held note may move: its parts say where it is at their time, and it goes straight from one to the next.
    private void FollowHold(long note, double start, ref double end, ref double place, ref double width)
    {
        double lastPlace = place, lastWidth = width;
        long part = _memory.Pointer(note + _spec.Next);
        for (int i = 0; part != 0 && i < MaxParts && TimeOf(part) is { } time; i++, part = _memory.Pointer(part + _spec.Next))
        {
            double nextPlace = _memory.Read<byte>(part + _spec.Place), nextWidth = _memory.Read<byte>(part + _spec.Width);
            if (end <= 0)
            {
                double share = time <= 0 ? 1 : -end / (time - end);
                place = lastPlace + Math.IEEERemainder(nextPlace - lastPlace, _spec.Places) * share;
                width = lastWidth + (nextWidth - lastWidth) * share;
            }
            (lastPlace, lastWidth, end) = (nextPlace, nextWidth, time);
        }
    }

    private double? TimeOf(long note)
    {
        float speed = _memory.Read<float>(note + _spec.Speed);
        double time = -_memory.Read<float>(note + _spec.Position) / speed * _spec.StepMs;
        return speed > 0 && double.IsFinite(time) ? time : null;
    }
}
