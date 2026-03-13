// FeatureEnginePullback.cs
using System;
using System.Runtime.CompilerServices;

namespace NinjaTrader.NinjaScript.Indicators
{
    // Order Flow Delta Engine
    public sealed class OrderFlowDeltaEngine
    {
        private readonly double _tickSize;
        private readonly double _tickValue;
        private RollingStats _deltaStats;
        private double _barDelta, _cvd, _cvdPrev;

        public double BarDelta { get; private set; }
        public double CVD { get; private set; }
        public double DeltaZScore { get; private set; }
        public double DeltaAcceleration { get; private set; }
        public bool BullishDivergence { get; private set; }
        public bool BearishDivergence { get; private set; }

        public OrderFlowDeltaEngine(double tickSize, double tickValue, int lookback = 20)
        {
            _tickSize = tickSize;
            _tickValue = tickValue;
            _deltaStats = new RollingStats(lookback);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void OnTrade(double price, long volume, bool isBuy)
        {
            double delta = isBuy ? volume : -volume;
            _barDelta += delta;
            _cvd += delta;
            BarDelta = _barDelta;
            CVD = _cvd;
        }

        public void OnBarClose(double closePrice, double openPrice)
        {
            double totalVol = Math.Max(1, Math.Abs(_barDelta) * 2);
            double normDelta = totalVol > 0 ? _barDelta / totalVol : 0;

            DeltaZScore = _deltaStats.Push(normDelta);

            DeltaAcceleration = _deltaStats.Count > 1
                ? normDelta - (_deltaStats.Mean - normDelta / _deltaStats.Count)
                : 0;

            bool priceUp = closePrice > openPrice;
            BullishDivergence = !priceUp && _cvd > _cvdPrev;
            BearishDivergence = priceUp && _cvd < _cvdPrev;

            _cvdPrev = _cvd;
            _barDelta = 0;
        }

        public void Reset()
        {
            _cvd = 0;
            _cvdPrev = 0;
            _barDelta = 0;
            _deltaStats.Reset();
        }
    }

    // Absorption Detector
    public sealed class AbsorptionDetector
    {
        private readonly double _tickSize;
        private readonly double _absThreshMult;
        private readonly double _deltaMaxPct;
        private RollingStats _volStats;

        public bool AbsorptionBull { get; private set; }
        public bool AbsorptionBear { get; private set; }
        public float AbsorptionScoreBull { get; private set; }
        public float AbsorptionScoreBear { get; private set; }
        public bool ExhaustionBull { get; private set; }
        public bool ExhaustionBear { get; private set; }

        public AbsorptionDetector(double tickSize, double absThreshMult = 0.75, double deltaMaxPct = 0.12)
        {
            _tickSize = tickSize;
            _absThreshMult = absThreshMult;
            _deltaMaxPct = deltaMaxPct;
            _volStats = new RollingStats(20);
        }

        public void OnBarClose(double closedDelta, double closedVol,
                                double highPrice, double lowPrice,
                                double openPrice, double closePrice,
                                bool stackedBull, bool stackedBear)
        {
            _volStats.Push(closedVol);
            AbsorptionBull = AbsorptionBear = false;
            ExhaustionBull = ExhaustionBear = false;

            if (_volStats.Count < 5) return;

            double mean = _volStats.Mean;
            double std = _volStats.StdDev;

            bool volSpike = closedVol > mean + _absThreshMult * std;
            bool deltaNeut = closedVol > 0 ? Math.Abs(closedDelta) / closedVol < _deltaMaxPct : false;

            if (volSpike && deltaNeut)
            {
                double range = highPrice - lowPrice;
                if (range > _tickSize * 2)
                {
                    double lowerWick = Math.Min(openPrice, closePrice) - lowPrice;
                    double upperWick = highPrice - Math.Max(openPrice, closePrice);

                    if (lowerWick / range > 0.40 && closedDelta >= 0)
                    {
                        AbsorptionBull = true;
                        AbsorptionScoreBull = (float)Math.Min(1.0, closedVol / (mean + std));
                    }

                    if (upperWick / range > 0.40 && closedDelta <= 0)
                    {
                        AbsorptionBear = true;
                        AbsorptionScoreBear = (float)Math.Min(1.0, closedVol / (mean + std));
                    }
                }
            }

            bool lowVol = closedVol < mean * 0.65;
            if (lowVol)
            {
                ExhaustionBull = closePrice < openPrice && closedDelta > 0;
                ExhaustionBear = closePrice > openPrice && closedDelta < 0;
            }
        }

        public void Reset() { _volStats.Reset(); }
    }

    // Finishing Move Detector
    public sealed class FinishingMoveDetector
    {
        private readonly double[] _lastTradeSizes = new double[8];
        private int _tradeIdx, _tradeCount, _sameDirectionCount;
        private bool _lastIsBuy;
        private readonly double _minVolume;

        public bool FinishingMoveBull { get; private set; }
        public bool FinishingMoveBear { get; private set; }
        public double FinishingStrength { get; private set; }
        public string FinishingDetail { get; private set; } = "";

        public FinishingMoveDetector(double minVolume = 10)
        {
            _minVolume = minVolume;
        }

        public void OnTick(long volume, bool isBuy)
        {
            if (isBuy == _lastIsBuy)
            {
                _sameDirectionCount++;
                _lastTradeSizes[_tradeIdx % 8] = volume;
                _tradeIdx++;
                _tradeCount = Math.Min(_tradeCount + 1, 8);
            }
            else
            {
                _sameDirectionCount = 1;
                _tradeIdx = 0;
                _tradeCount = 1;
                _lastTradeSizes[0] = volume;
                _lastIsBuy = isBuy;
            }

            FinishingMoveBull = FinishingMoveBear = false;
            FinishingStrength = 0;

            if (_tradeCount >= 4)
            {
                int n = Math.Min(_tradeCount, 6);
                double first = _lastTradeSizes[(_tradeIdx - n + 8) % 8];
                double last = _lastTradeSizes[(_tradeIdx - 1 + 8) % 8];
                bool shrinking = last < first * 0.6 && first > _minVolume;

                if (shrinking && _sameDirectionCount >= 4)
                {
                    FinishingStrength = Math.Min(1.0, (first - last) / Math.Max(1, first));
                    if (!_lastIsBuy)
                    {
                        FinishingMoveBull = true;
                        FinishingDetail = $"Finishing BULL: {first:F0}→{last:F0}";
                    }
                    else
                    {
                        FinishingMoveBear = true;
                        FinishingDetail = $"Finishing BEAR: {first:F0}→{last:F0}";
                    }
                }
            }
        }

        public void Reset()
        {
            _tradeIdx = _tradeCount = _sameDirectionCount = 0;
        }
    }

    // Feature Snapshot
    public struct FeatureSnapshot
    {
        public double BarDelta;
        public double CVD;
        public double DeltaZScore;
        public double DeltaAcceleration;
        public bool BullishDivergence;
        public bool BearishDivergence;

        public bool AbsorptionBull;
        public bool AbsorptionBear;
        public float AbsorptionScoreBull;
        public float AbsorptionScoreBear;

        public bool ExhaustionBull;
        public bool ExhaustionBear;

        public bool FinishingMoveBull;
        public bool FinishingMoveBear;
        public double FinishingStrength;
        public string FinishingDetail;

        public int SnapshotBar;
        public bool IsValid;
    }

    public sealed class FeatureEnginePullback
    {
        public readonly OrderFlowDeltaEngine Delta;
        public readonly AbsorptionDetector Absorption;
        public readonly FinishingMoveDetector Finishing;

        private FeatureSnapshot _snap;

        public FeatureEnginePullback(double tickSize, double tickValue)
        {
            Delta = new OrderFlowDeltaEngine(tickSize, tickValue);
            Absorption = new AbsorptionDetector(tickSize);
            Finishing = new FinishingMoveDetector();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void OnTrade(double price, long volume, bool isBuy)
        {
            Delta.OnTrade(price, volume, isBuy);
            Finishing.OnTick(volume, isBuy);
        }

        public void OnBarClose(double closedDelta, double closedVol,
                                double highPrice, double lowPrice,
                                double openPrice, double closePrice,
                                bool stackedBull, bool stackedBear,
                                int currentBar)
        {
            Delta.OnBarClose(closePrice, openPrice);
            Absorption.OnBarClose(closedDelta, closedVol, highPrice, lowPrice,
                                   openPrice, closePrice, stackedBull, stackedBear);

            _snap.BarDelta = Delta.BarDelta;
            _snap.CVD = Delta.CVD;
            _snap.DeltaZScore = Delta.DeltaZScore;
            _snap.DeltaAcceleration = Delta.DeltaAcceleration;
            _snap.BullishDivergence = Delta.BullishDivergence;
            _snap.BearishDivergence = Delta.BearishDivergence;

            _snap.AbsorptionBull = Absorption.AbsorptionBull;
            _snap.AbsorptionBear = Absorption.AbsorptionBear;
            _snap.AbsorptionScoreBull = Absorption.AbsorptionScoreBull;
            _snap.AbsorptionScoreBear = Absorption.AbsorptionScoreBear;
            _snap.ExhaustionBull = Absorption.ExhaustionBull;
            _snap.ExhaustionBear = Absorption.ExhaustionBear;

            _snap.FinishingMoveBull = Finishing.FinishingMoveBull;
            _snap.FinishingMoveBear = Finishing.FinishingMoveBear;
            _snap.FinishingStrength = Finishing.FinishingStrength;
            _snap.FinishingDetail = Finishing.FinishingDetail;

            _snap.SnapshotBar = currentBar;
            _snap.IsValid = closedVol > 0;
        }

        public ref FeatureSnapshot GetSnapshot() => ref _snap;

        public void Reset()
        {
            Delta.Reset();
            Absorption.Reset();
            Finishing.Reset();
            _snap = default;
        }
    }
}