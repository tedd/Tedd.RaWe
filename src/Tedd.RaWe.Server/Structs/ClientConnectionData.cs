using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace Tedd.RaWe.Server.Structs;

[StructLayout(LayoutKind.Explicit, Size = sizeof(int) + sizeof(long) + sizeof(int), CharSet = CharSet.Ansi)]
internal struct ClientConnectionData
{
    [FieldOffset(0)] public readonly int Id;
    [FieldOffset(0)] private int IntId;
    [FieldOffset(sizeof(int))] public long StartTime;
    [FieldOffset(sizeof(int) + sizeof(long))] public byte IsCancelledB;
    //[FieldOffset(sizeof(int)+sizeof(long) + sizeof(int))] public int BytesSent;

    [Experimental("INTERNAL_ONLY")]
    internal ClientConnectionData(int id)
    {
        IntId = id;
        Reset();
    }


    public void Reset()
    {
        StartTime = System.Environment.TickCount64;
        IsCancelled = false;
    }
    public long ElapsedMilliseconds => System.Environment.TickCount64 - StartTime;
    public bool IsCancelled
    {
        get => IsCancelledB != 0;
        set => IsCancelledB = value ? (byte)1 : (byte)0;
    }
}