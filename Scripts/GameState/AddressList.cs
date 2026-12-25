using System;
using System.Runtime.InteropServices;

namespace Xrcade.GameState;

/// <summary>Reads a list of pointers again and again. While they stay the same it gives back the same array.</summary>
internal sealed class AddressList
{
    private long[] _buffer = Array.Empty<long>(), _items = Array.Empty<long>();

    /// <returns>Empty when it cannot be read.</returns>
    public long[] Read(ProcessMemory memory, long start, int count)
    {
        if (_buffer.Length < count)
            _buffer = new long[count];
        var read = _buffer.AsSpan(0, count);
        if (count > 0 && !memory.TryRead(start, MemoryMarshal.AsBytes(read)))
            read = default;
        if (!read.SequenceEqual(_items))
            _items = read.ToArray();
        return _items;
    }
}
