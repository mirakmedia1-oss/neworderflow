// PullbackHunterEngine.cs
using System;
using System.Runtime.CompilerServices;

namespace NinjaTrader.NinjaScript.Indicators
{
    public enum TrendDirection { Bull, Bear, None }

    public struct PullbackAnalysis
    {
        public bool IsPullbackDetected;
        public double PullbackDepthTicks;
        public double PullbackPct;
        public bool IsEndOfPullback;
        public double EntryPrice;
        public double StopLossPrice;
        public double TargetPrice;
        public double ConvictionScore;
        public string Reason;
        public TrendDirection Trend;
        public double TrendPeak;
        public double TrendStart;
        public double PullbackLow;
        public double PullbackHigh;
        public bool ApexConstrained;
    }

    public sealed class PullbackHunterEngine
    {
        private readonly FeatureEnginePullback _m2;
        private readonly DOMEngine _domEngine;
        private readonly double _tickSize;
        private readonly double _tickValue;
        private readonly double _minPullbackTicks;
        private readonly double _minTrendMoveTicks;

        private TrendDirection _currentTrend = TrendDirection.None;
        private double _trendPeakPrice = 0;
        private double _trendStartPrice = 0;
        private double _pullbackLow = double.MaxValue;
        private double _pullbackHigh = double.MinValue;
        private int _barsSinceTrendStart = 0;
        private int _barsInPullback = 0;

        private readonly double _cvdTrendThreshold = 0.5;

        public PullbackHunterEngine(FeatureEnginePullback m2, DOMEngine domEngine, 
                                     double tickSize, double tickValue,
                                     int minPullbackTicks = 5, int minTrendTicks = 15)
        {
            _m2 = m2 ?? throw new ArgumentNullException(nameof(m2));
            _domEngine = domEngine ?? throw new ArgumentNullException(nameof(domEngine));
            _tickSize = tickSize > 0 ? tickSize : 0.1;
            _tickValue = tickValue > 0 ? tickValue : 10.0;
            _minPullbackTicks = minPullbackTicks;
            _minTrendMoveTicks = minTrendTicks;
        }

        public void UpdateTrend(double currentPrice)
        {
            var m2Snap = _m2.GetSnapshot();
            _barsSinceTrendStart++;

            bool newHigh = currentPrice > _trendPeakPrice;
            bool cvdBull = m2Snap.CVD > _cvdTrendThreshold;
            bool deltaBull = m2Snap.DeltaZScore > 1.0;

            if (newHigh && (cvdBull || deltaBull))
            {
                if (_currentTrend != TrendDirection.Bull)
                {
                    _currentTrend = TrendDirection.Bull;
                    _trendStartPrice = _trendPeakPrice > 0 ? _trendPeakPrice : currentPrice - _minTrendMoveTicks * _tickSize;
                    _barsSinceTrendStart = 0;
                }
                _trendPeakPrice = currentPrice;
                _pullbackLow = currentPrice;
                _pullbackHigh = currentPrice;
                _barsInPullback = 0;
                return;
            }

            bool newLow = currentPrice < _trendPeakPrice;
            bool cvdBear = m2Snap.CVD < -_cvdTrendThreshold;
            bool deltaBear = m2Snap.DeltaZScore < -1.0;

            if (newLow && (cvdBear || deltaBear))
            {
                if (_currentTrend != TrendDirection.Bear)
                {
                    _currentTrend = TrendDirection.Bear;
                    _trendStartPrice = _trendPeakPrice < double.MaxValue ? _trendPeakPrice : currentPrice + _minTrendMoveTicks * _tickSize;
                    _barsSinceTrendStart = 0;
                }
                _trendPeakPrice = currentPrice;
                _pullbackHigh = currentPrice;
                _pullbackLow = currentPrice;
                _barsInPullback = 0;
                return;
            }

            if (_currentTrend == TrendDirection.Bull && currentPrice < _trendPeakPrice)
            {
                if (currentPrice < _pullbackLow)
                {
                    _pullbackLow = currentPrice;
                    _barsInPullback++;
                }
            }
            else if (_currentTrend == TrendDirection.Bear && currentPrice > _trendPeakPrice)
            {
                if (currentPrice > _pullbackHigh)
                {
                    _pullbackHigh = currentPrice;
                    _barsInPullback++;
                }
            }
        }

        public PullbackAnalysis Analyze(double currentPrice, double startOfDayProfit = 0)
        {
            if (_currentTrend == TrendDirection.None)
                return new PullbackAnalysis { Trend = TrendDirection.None, ConvictionScore = 0 };

            bool isUptrend = _currentTrend == TrendDirection.Bull;

            double depth = isUptrend
                ? (_trendPeakPrice - currentPrice) / _tickSize
                : (currentPrice - _trendPeakPrice) / _tickSize;

            double trendRange = Math.Abs(_trendPeakPrice - _trendStartPrice) / _tickSize;
            double retracePct = trendRange > 0 ? depth / trendRange : 0;

            bool isPullback = depth > _minPullbackTicks;

            if (!isPullback)
            {
                return new PullbackAnalysis
                {
                    Trend = _currentTrend,
                    IsPullbackDetected = false,
                    PullbackDepthTicks = depth,
                    PullbackPct = retracePct,
                    TrendPeak = _trendPeakPrice,
                    TrendStart = _trendStartPrice,
                    PullbackLow = _pullbackLow,
                    PullbackHigh = _pullbackHigh,
                    ConvictionScore = 0
                };
            }

            bool endOfPullback = false;
            double conviction = 0;
            string reason = "";

            var m2Snap = _m2.GetSnapshot();
            var domSnap = _domEngine.Snap;

            if (isUptrend)
            {
                if (m2Snap.AbsorptionBull)
                {
                    endOfPullback = true;
                    conviction += m2Snap.AbsorptionScoreBull * 4;
                    reason += $"ABS+{m2Snap.AbsorptionScoreBull:F1} ";
                }

                if (domSnap.BidWallActive && domSnap.BidWallPrice < currentPrice &&
                    domSnap.BidWallPrice > _pullbackLow)
                {
                    endOfPullback = true;
                    conviction += 3;
                    reason += "WALL+ ";
                }

                if (m2Snap.ExhaustionBear)
                {
                    endOfPullback = true;
                    conviction += 2.5;
                    reason += "EXH+ ";
                }

                if (m2Snap.FinishingMoveBull)
                {
                    endOfPullback = true;
                    conviction += m2Snap.FinishingStrength * 3;
                    reason += $"FINISH+{m2Snap.FinishingStrength:F1} ";
                }

                if (m2Snap.CVD > -5 && m2Snap.DeltaZScore > -0.5)
                {
                    conviction += 2;
                    reason += "CVD+ ";
                }

                if (m2Snap.BullishDivergence)
                {
                    conviction += 3;
                    reason += "DIV+ ";
                }

                if (domSnap.IcebergBuy)
                {
                    conviction += 2;
                    reason += "ICE+ ";
                }

                if (domSnap.StackedBullDOM && domSnap.StackedBullCount >= 3)
                {
                    conviction += 2;
                    reason += "STK+ ";
                }
            }
            else
            {
                if (m2Snap.AbsorptionBear)
                {
                    endOfPullback = true;
                    conviction += m2Snap.AbsorptionScoreBear * 4;
                    reason += $"ABS-{m2Snap.AbsorptionScoreBear:F1} ";
                }

                if (domSnap.AskWallActive && domSnap.AskWallPrice > currentPrice &&
                    domSnap.AskWallPrice < _pullbackHigh)
                {
                    endOfPullback = true;
                    conviction += 3;
                    reason += "WALL- ";
                }

                if (m2Snap.ExhaustionBull)
                {
                    endOfPullback = true;
                    conviction += 2.5;
                    reason += "EXH- ";
                }

                if (m2Snap.FinishingMoveBear)
                {
                    endOfPullback = true;
                    conviction += m2Snap.FinishingStrength * 3;
                    reason += $"FINISH-{m2Snap.FinishingStrength:F1} ";
                }

                if (m2Snap.CVD < 5 && m2Snap.DeltaZScore < 0.5)
                {
                    conviction += 2;
                    reason += "CVD- ";
                }

                if (m2Snap.BearishDivergence)
                {
                    conviction += 3;
                    reason += "DIV- ";
                }

                if (domSnap.IcebergSell)
                {
                    conviction += 2;
                    reason += "ICE- ";
                }

                if (domSnap.StackedBearDOM && domSnap.StackedBearCount >= 3)
                {
                    conviction += 2;
                    reason += "STK- ";
                }
            }

            if (retracePct > 0.38 && retracePct < 0.62)
            {
                conviction += 1.5;
                reason += "FIB+ ";
            }

            if (_barsInPullback > 8)
            {
                conviction -= 2;
                reason += "LONG- ";
            }

            double spread = (domSnap.AskWallActive && domSnap.BidWallActive) 
                ? Math.Abs(domSnap.AskWallPrice - domSnap.BidWallPrice) / _tickSize 
                : 0;
            if (spread > 5)
            {
                conviction -= 1.5;
                reason += "SPREAD- ";
            }

            conviction = Math.Max(0, Math.Min(10, conviction));

            double slFromPullback = isUptrend
                ? _pullbackLow - (2 * _tickSize)
                : _pullbackHigh + (2 * _tickSize);

            double target = _trendPeakPrice;

            bool apexConstrained = false;
            double finalSL = slFromPullback;

            if (startOfDayProfit > 0)
            {
                double maxAdverseExcursion = startOfDayProfit * 0.30;
                double maxSLDistanceTicks = maxAdverseExcursion / _tickValue;
                
                double apexMaxSLPrice = isUptrend
                    ? currentPrice - (maxSLDistanceTicks * _tickSize)
                    : currentPrice + (maxSLDistanceTicks * _tickSize);

                if (isUptrend)
                {
                    finalSL = Math.Max(slFromPullback, apexMaxSLPrice);
                    if (finalSL > slFromPullback + _tickSize)
                    {
                        apexConstrained = true;
                        reason += "APEX30% ";
                    }
                }
                else
                {
                    finalSL = Math.Min(slFromPullback, apexMaxSLPrice);
                    if (finalSL < slFromPullback - _tickSize)
                    {
                        apexConstrained = true;
                        reason += "APEX30% ";
                    }
                }
            }

            return new PullbackAnalysis
            {
                Trend = _currentTrend,
                IsPullbackDetected = true,
                PullbackDepthTicks = depth,
                PullbackPct = retracePct,
                IsEndOfPullback = endOfPullback && conviction >= 5,
                EntryPrice = currentPrice,
                StopLossPrice = finalSL,
                TargetPrice = target,
                ConvictionScore = conviction,
                Reason = reason.Trim(),
                TrendPeak = _trendPeakPrice,
                TrendStart = _trendStartPrice,
                PullbackLow = _pullbackLow,
                PullbackHigh = _pullbackHigh,
                ApexConstrained = apexConstrained
            };
        }

        public void Reset()
        {
            _currentTrend = TrendDirection.None;
            _trendPeakPrice = 0;
            _trendStartPrice = 0;
            _pullbackLow = double.MaxValue;
            _pullbackHigh = double.MinValue;
            _barsSinceTrendStart = 0;
            _barsInPullback = 0;
        }
    }
}