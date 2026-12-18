using System;
using System.Runtime.CompilerServices;

namespace FakeModB
{
    public class ModB
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Boom() => throw new NullReferenceException("ModB broke");

        public class Inventory<T>
        {
            public class Slot { }
        }
    }
}
