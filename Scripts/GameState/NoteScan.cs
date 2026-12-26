using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Xrcade.GameState;

/// <summary>A note as the game has it now. The times are ms from now, negative for the past.</summary>
/// <param name="End">When a held note ends; the same as <paramref name="Start"/> for others.</param>
/// <param name="Done">The game has judged it.</param>
public readonly record struct NoteView(double Start, double End, bool Done, NoteKind Kind, string Area, int Place, int Width, string Type);

/// <summary>The notes of one player's song: their addresses. The same array as long as they stay the same.</summary>
public readonly record struct NoteList(int Player, long Start, long[] Notes);

public interface INoteSource
{
    /// <summary>The lists of the songs that run, null while the game is not that far.</summary>
    IReadOnlyList<NoteList> Lists();

    /// <summary>False for notes that do not count, for example of another kind.</summary>
    bool TryLook(long note, out NoteView view);
}

/// <summary>
/// Picks the notes that are due out of a whole song. A note far away is looked at again only after half the time
/// that is left, so a song of a thousand notes costs a few reads.
/// </summary>
public sealed class NoteScan
{
    /// <summary>A note is due this long before its time, and one to hit this long after it.</summary>
    public const double EarlyMs = 150, LateMs = 150;

    private const double LookAgainMs = 1000; // the game may use the same objects for the next song

    private sealed class Song
    {
        public long Start;
        public long[] Notes;
        public double[] NextLook;
    }

    private readonly Dictionary<int, Song> _songs = new();
    private readonly List<LiveNote> _due = new();

    public LiveNote[] Due { get; private set; } = Array.Empty<LiveNote>();

    /// <summary>True while a song has notes, also when none is due.</summary>
    public bool HasSong { get; private set; }

    /// <param name="now">In ms, from any clock that only goes forward.</param>
    public void Update(INoteSource source, double now)
    {
        _due.Clear();
        var lists = source.Lists();
        HasSong = lists is { Count: > 0 };
        for (int i = 0; lists != null && i < lists.Count; i++)
            Look(source, lists[i], SongOf(i, lists[i], now), now);
        if (!CollectionsMarshal.AsSpan(_due).SequenceEqual(Due))
            Due = _due.ToArray();
    }

    private Song SongOf(int index, NoteList list, double now)
    {
        if (_songs.TryGetValue(index, out var song) && song.Start == list.Start && ReferenceEquals(song.Notes, list.Notes))
            return song;
        song = new Song { Start = list.Start, Notes = list.Notes, NextLook = new double[list.Notes.Length] };
        Array.Fill(song.NextLook, now);
        return _songs[index] = song;
    }

    private void Look(INoteSource source, NoteList list, Song song, double now)
    {
        for (int i = 0; i < song.Notes.Length; i++)
        {
            if (now < song.NextLook[i])
                continue;
            song.NextLook[i] = now + LookAgainMs;
            if (!source.TryLook(song.Notes[i], out var note) || note.Done)
                continue;
            if (note.Start > EarlyMs)
            {
                song.NextLook[i] = now + Math.Min(LookAgainMs, (note.Start - EarlyMs) / 2);
                continue;
            }
            if (note.Kind == NoteKind.Hold ? note.End < 0 : note.Start < -LateMs)
                continue;
            song.NextLook[i] = now;
            _due.Add(new LiveNote(((long)list.Player << 32) + i, list.Player, note.Kind, note.Area, note.Place, note.Width, note.Type));
        }
    }
}
