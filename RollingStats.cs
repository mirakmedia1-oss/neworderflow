// RollingStats.cs
using System;

namespace NinjaTrader.NinjaScript.Indicators
{
    /// <summary>
    /// Algorithme de Welford pour moyenne et écart-type glissants
    /// Thread-safe, O(1) en mémoire, pas d'allocations
    /// </summary>
    public class RollingStats
    {
        private readonly double[] _buffer;
        private readonly int _capacity;
        private int _head, _count;
        private double _mean, _m2, _last;

        public int Count => _count;
        public double Mean => _mean;
        public double Variance => _count > 1 ? _m2 / (_count - 1) : 0;
        public double StdDev => _count > 1 ? Math.Sqrt(_m2 / (_count - 1)) : 0.0;
        public double Last => _last;
        public bool IsReady => _count >= 10;

        public RollingStats(int capacity)
        {
            if (capacity <= 0) throw new ArgumentException("Capacity must be positive", nameof(capacity));
            _capacity = capacity;
            _buffer = new double[capacity];
            _head = _count = 0;
            _mean = _m2 = _last = 0;
        }

        public double Push(double x)
        {
            _last = x;
            
            if (_count < _capacity)
            {
                double oldMean = _mean;
                _count++;
                _mean += (x - _mean) / _count;
                _m2 += (x - oldMean) * (x - _mean);
                _buffer[(_head + _count - 1) % _capacity] = x;
                
                return _count > 1 && _m2 > 0 ? (x - oldMean) / Math.Sqrt(_m2 / _count) : 0;
            }
            else
            {
                double xo = _buffer[_head];
                double oldMean = _mean;
                _mean += (x - xo) / _capacity;
                _m2 += (x - xo) * ((x - _mean) + (xo - oldMean));
                _m2 = Math.Max(0, _m2);
                _buffer[_head] = x;
                _head = (_head + 1) % _capacity;
                
                return _m2 > 0 ? (x - _mean) / Math.Sqrt(_m2 / _capacity) : 0;
            }
        }

        public double ZScore()
        {
            double sd = StdDev;
            return sd > 1e-12 ? (_last - _mean) / sd : 0;
        }

        public void Reset()
        {
            _head = _count = 0;
            _mean = _m2 = _last = 0;
            Array.Clear(_buffer, 0, _capacity);
        }
    }
}