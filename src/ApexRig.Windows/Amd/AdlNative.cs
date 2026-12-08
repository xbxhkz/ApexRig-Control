using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using ApexRig.Core.Amd;

namespace ApexRig.Windows.Amd;

/// <summary>
/// ADL (atiadlxx.dll) application-profile calls. Structs and constants from the ADL SDK headers
/// (github.com/GPUOpen-LibrariesAndSDKs/display-library, commit 84c881cb2136f04287eb3af12de00a9e2867aa9e,
/// include/adl_structures.h, adl_defines.h); prototypes from AMD's ADL docs (group__APPPROFILESAPI). Pinned in
/// AdlProfilesTests. Every buffer ADL returns is allocated by <see cref="Alloc"/>, so its size is known and parsing
/// never reads past it.
/// </summary>
internal static unsafe class Adl
{
    public const int Ok = 0;
    public const int PropertyNameLength = 64;              // ADL_APP_PROFILE_PROPERTY_LENGTH
    public const int RecordHeader = PropertyNameLength + 8; // strName[64], eType, iDataSize
    public const int TypeBinary = 0, TypeBoolean = 1, TypeDword = 2, TypeQword = 3, TypeEnumerated = 4, TypeString = 5;
    private const int MaxRecords = 4096;

    /// <summary>ADLPropertyRecordCreate: wchar_t* name, ADLProfilePropertyType type, wchar_t* value.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct PropertyRecordCreate
    {
        public nint Name;
        public int Type;
        public nint Value;
    }

    private static readonly ConcurrentDictionary<nint, int> Sizes = new();

    /// <summary>ADL_MAIN_MALLOC_CALLBACK. Freed with <see cref="Free"/>.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    public static nint Alloc(int size)
    {
        if (size <= 0) return 0;
        var p = Marshal.AllocCoTaskMem(size);
        Sizes[p] = size;
        return p;
    }

    public static void Free(nint p)
    {
        if (p == 0) return;
        Sizes.TryRemove(p, out _);
        Marshal.FreeCoTaskMem(p);
    }

    /// <returns>The bytes of a buffer ADL allocated through <see cref="Alloc"/>, or null when it wasn't one of ours.</returns>
    public static byte[]? Copy(nint p) =>
        p != 0 && Sizes.TryGetValue(p, out var size) ? new Span<byte>((void*)p, size).ToArray() : null;

    /// <summary>
    /// ADLApplicationProfile: int iCount, then iCount PropertyRecords (strName[64], eType, iDataSize, uData[iDataSize]),
    /// each starting on a 4-byte boundary. Values become text: numbers in decimal, strings and UTF-16 binary as text,
    /// other binary as hex.
    /// </summary>
    /// <returns>null when the buffer is short, the count or a size is out of range, or a name is empty.</returns>
    public static Dictionary<string, (int Type, string Value)>? ParseProfile(byte[] buffer)
    {
        if (buffer.Length < 4) return null;
        var count = BinaryPrimitives.ReadInt32LittleEndian(buffer);
        if (count is < 0 or > MaxRecords) return null;
        var result = new Dictionary<string, (int, string)>(StringComparer.Ordinal);
        var offset = 4;
        for (var i = 0; i < count; i++)
        {
            if (offset > buffer.Length - RecordHeader) return null;
            var nameBytes = buffer.AsSpan(offset, PropertyNameLength);
            var nul = nameBytes.IndexOf((byte)0);
            var name = Encoding.ASCII.GetString(nul < 0 ? nameBytes : nameBytes[..nul]);
            var type = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(offset + PropertyNameLength));
            var size = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(offset + PropertyNameLength + 4));
            if (name.Length == 0 || size < 0 || size > buffer.Length - offset - RecordHeader) return null;
            result[name] = (type, Text(type, buffer.AsSpan(offset + RecordHeader, size)));
            offset += (RecordHeader + size + 3) / 4 * 4;
        }
        return result;
    }

    private static string Text(int type, ReadOnlySpan<byte> data) => type switch
    {
        TypeDword or TypeBoolean or TypeEnumerated when data.Length >= 4 => BinaryPrimitives.ReadUInt32LittleEndian(data).ToString(System.Globalization.CultureInfo.InvariantCulture),
        TypeQword when data.Length >= 8 => BinaryPrimitives.ReadUInt64LittleEndian(data).ToString(System.Globalization.CultureInfo.InvariantCulture),
        TypeString => Utf16(data) ?? Encoding.ASCII.GetString(data).TrimEnd('\0'),
        _ => UmdText.Decode(data.ToArray()) ?? Convert.ToHexString(data),
    };

    private static string? Utf16(ReadOnlySpan<byte> data)
    {
        if (data.Length % 2 != 0) return null;
        var s = Encoding.Unicode.GetString(data).TrimEnd('\0');
        return s.All(c => c is >= ' ' and <= '~') ? s : null;
    }
}
