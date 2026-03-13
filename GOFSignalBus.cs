// GOFSignalBus.cs
using System;

namespace NinjaTrader.NinjaScript.Indicators
{
    public static class GOFSignalBus
    {
        public struct SignalPacket
        {
            public bool IsNew;
            public string Direction;
            public double EntryPrice;
            public double SLPrice;
            public double TPPrice;
            public double Score;
            public int Qty;
            public long EmittedMs;
            public string Reason;
            public bool ApexConstrained;
        }

        private static volatile SignalPacket _latest;
        private static readonly object _lock = new object();

        public static void Emit(SignalPacket p)
        {
            lock (_lock)
            {
                p.IsNew = true;
                _latest = p;
            }
        }

        public static bool TryConsume(out SignalPacket p)
        {
            lock (_lock)
            {
                p = _latest;
                if (!p.IsNew)
                {
                    p = default;
                    return false;
                }
                _latest.IsNew = false;
                return true;
            }
        }

        public static SignalPacket Peek()
        {
            lock (_lock) return _latest;
        }
    }
}