using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace Tedd.RaWe.Server.Structs;
[StructLayout(LayoutKind.Explicit, Size = 64)]
internal struct HttpServerData
{
    [FieldOffset(0)]
    public int Connections;

    //// By placing this at offset 64, we ensure it is on a different cache line
    //// from first, assuming the struct itself is aligned to a 64-byte boundary.
    //[FieldOffset(64)]
    //public long blabla;
}
