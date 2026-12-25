using System;
using System.Collections.Generic;

namespace Xrcade.GameState;

/// <summary>
/// Finds classes, fields and objects of a game whose scripts run in Mono, by name and only by reading its memory.
/// The numbers are the layout of the 64-bit runtime (mono-2.0-bdwgc.dll) of Unity 2018.4, checked against its own
/// exported functions. In a runtime with another layout no class is found, and nothing is read.
/// </summary>
public sealed class MonoRuntime
{
    public const string DllName = "mono-2.0-bdwgc.dll";

    // Objects of the garbage collector start with a pointer to their vtable, which starts with the class.
    private const int ArrayLength = 0x18, ArrayItems = 0x20, ListItems = 0x10, ListSize = 0x18, ObjectHeader = 0x10;
    private const int DomainAssemblies = 0xC8, DomainId = 0xBC;
    private const int AssemblyName = 0x10, AssemblyImage = 0x60;
    private const int ImageClasses = 0x4C0, HashSize = 0x18, HashTable = 0x20;
    private const int ClassParent = 0x30, ClassName = 0x48, ClassNamespace = 0x50, ClassVtableSize = 0x5C, ClassFields = 0x98,
        ClassRuntimeInfo = 0xD0, ClassFieldCount = 0x100, ClassNext = 0x108;
    private const int VtableMethods = 0x40;
    private const int FieldSize = 0x20, FieldName = 0x8, FieldOffset = 0x18;
    private const int TypeKind = 0xA, ValueType = 0x11;
    private const int MaxItems = 100_000;

    /// <param name="Offset">Bytes from the start of the object, or from the start of the static fields.</param>
    private readonly record struct Field(long Type, int Offset);

    private readonly ProcessMemory _memory;
    private readonly long _domain;
    private readonly Dictionary<(long Class, string Path), int> _offsets = new();

    private MonoRuntime(ProcessMemory memory, long domain)
    {
        _memory = memory;
        _domain = domain;
    }

    /// <summary>Null until the game has started its scripts.</summary>
    public static MonoRuntime Open(ProcessMemory memory)
    {
        long dll = memory.Module(DllName).Start;
        long function = dll == 0 ? 0 : ExportOf(memory, dll, "mono_get_root_domain");
        // mov rax, [rip + distance]; ret
        if (function == 0 || (memory.Read<uint>(function) & 0xFFFFFF) != 0x058B48 || memory.Read<byte>(function + 7) != 0xC3)
            return null;
        long domain = memory.Pointer(function + 7 + memory.Read<int>(function + 3));
        return domain == 0 ? null : new MonoRuntime(memory, domain);
    }

    /// <summary>Address of a class, 0 while the game has not used it yet.</summary>
    /// <param name="fullName">With its namespace, "Some.Place.Name".</param>
    public long FindClass(string assembly, string fullName)
    {
        int dot = fullName.LastIndexOf('.');
        string space = dot < 0 ? "" : fullName[..dot], name = fullName[(dot + 1)..];
        long node = _memory.Pointer(_domain + DomainAssemblies);
        for (int i = 0; node != 0 && i < 1000; i++, node = _memory.Pointer(node + 8))
        {
            long found = _memory.Pointer(node);
            if (_memory.Text(_memory.Pointer(found + AssemblyName)) == assembly)
                return FindInImage(_memory.Pointer(found + AssemblyImage), space, name);
        }
        return 0;
    }

    private long FindInImage(long image, string space, string name)
    {
        long table = _memory.Pointer(image + ImageClasses + HashTable);
        int size = _memory.Read<int>(image + ImageClasses + HashSize);
        for (int i = 0; i < size && size < MaxItems; i++)
        {
            long found = _memory.Pointer(table + 8L * i);
            for (int steps = 0; found != 0 && steps < 1000; steps++, found = _memory.Pointer(found + ClassNext))
            {
                if (_memory.Text(_memory.Pointer(found + ClassName)) == name
                    && _memory.Text(_memory.Pointer(found + ClassNamespace)) == space)
                    return found;
            }
        }
        return 0;
    }

    /// <summary>Address of a static field, 0 while the class is not set up or has no such field.</summary>
    public long StaticField(long type, string name)
    {
        if (FindField(type, name) is not { } field)
            return 0;
        long info = _memory.Pointer(type + ClassRuntimeInfo);
        int domainId = _memory.Read<int>(_domain + DomainId);
        if (info == 0 || domainId < 0 || domainId > _memory.Read<ushort>(info))
            return 0;
        long vtable = _memory.Pointer(info + 8 + 8L * domainId);
        long data = vtable == 0 ? 0 : _memory.Pointer(vtable + VtableMethods + 8L * _memory.Read<int>(type + ClassVtableSize));
        return data == 0 ? 0 : data + field.Offset;
    }

    /// <summary>Class of an object, 0 for null.</summary>
    public long ClassOf(long instance) => _memory.Pointer(_memory.Pointer(instance));

    /// <summary>
    /// Where a field is in the objects of a class. "outer.inner" is a field of a struct that is a field; -1: there is none.
    /// </summary>
    public int OffsetOf(long type, string path)
    {
        if (type == 0)
            return -1;
        if (_offsets.TryGetValue((type, path), out int known))
            return known;
        int offset = 0;
        long at = type;
        string[] names = path.Split('.');
        for (int i = 0; i < names.Length; i++)
        {
            if (FindField(at, names[i]) is not { } field)
                return -1;
            // Offsets of a struct's fields are counted as if it were an object of its own.
            offset += field.Offset - (i == 0 ? 0 : ObjectHeader);
            if (i == names.Length - 1)
                break;
            if (_memory.Read<byte>(field.Type + TypeKind) != ValueType)
                return -1;
            at = _memory.Pointer(field.Type);
        }
        return _offsets[(type, path)] = offset;
    }

    /// <summary>The object at the end of a path of fields, "first.second"; 0 when one of them is null or missing.</summary>
    public long Follow(long instance, string path)
    {
        foreach (string name in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            int offset = OffsetOf(ClassOf(instance), name);
            if (offset < 0)
                return 0;
            instance = _memory.Pointer(instance + offset);
        }
        return instance;
    }

    /// <summary>Where the objects of an array are, and how many.</summary>
    public (long Start, int Count) Array(long array) => Checked(array + ArrayItems, _memory.Read<int>(array + ArrayLength));

    /// <summary>Where the objects of a List are, and how many.</summary>
    public (long Start, int Count) List(long list) =>
        Checked(_memory.Pointer(list + ListItems) + ArrayItems, _memory.Read<int>(list + ListSize));

    private static (long, int) Checked(long start, int count) => count is > 0 and <= MaxItems ? (start, count) : (0, 0);

    private Field? FindField(long type, string name)
    {
        for (int depth = 0; type != 0 && depth < 32; depth++, type = _memory.Pointer(type + ClassParent))
        {
            long fields = _memory.Pointer(type + ClassFields);
            int count = _memory.Read<int>(type + ClassFieldCount);
            for (int i = 0; fields != 0 && i < count && count < MaxItems; i++)
            {
                long field = fields + (long)i * FieldSize;
                if (_memory.Text(_memory.Pointer(field + FieldName)) == name)
                    return new Field(_memory.Pointer(field), _memory.Read<int>(field + FieldOffset));
            }
        }
        return null;
    }

    private static long ExportOf(ProcessMemory memory, long module, string name)
    {
        long header = module + memory.Read<int>(module + 0x3C);
        if (memory.Read<uint>(header) != 0x4550 || memory.Read<ushort>(header + 0x18) != 0x20B)
            return 0;
        long exports = module + memory.Read<uint>(header + 0x88);
        long names = module + memory.Read<uint>(exports + 0x20);
        // The names are sorted.
        int low = 0, high = memory.Read<int>(exports + 0x18) - 1;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            int order = string.CompareOrdinal(memory.Text(module + memory.Read<uint>(names + 4L * middle)), name);
            if (order == 0)
            {
                int number = memory.Read<ushort>(module + memory.Read<uint>(exports + 0x24) + 2L * middle);
                return module + memory.Read<uint>(module + memory.Read<uint>(exports + 0x1C) + 4L * number);
            }
            (low, high) = order < 0 ? (middle + 1, high) : (low, middle - 1);
        }
        return 0;
    }
}
