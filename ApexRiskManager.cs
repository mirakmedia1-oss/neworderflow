// ApexRiskManager.cs
using System;

namespace NinjaTrader.NinjaScript.Indicators
{
    public struct ApexRiskSnapshot
    {
        public double AccountSize;
        public double DrawdownAmount;
        public double SafetyNet;
        public double CurrentNLV;
        public double HighestNLV;
        public double LiquidationThreshold;
        public bool ThresholdLocked;
        public double ConsistencyRatio;
        public double BestDayProfit;
        public double TotalCycleProfit;
        public double RiskMultiplier;
        public bool IsBreached;
        public string LastAlert;
    }

    public sealed class ApexRiskManager
    {
        private readonly double _accountSize;
        private readonly double _drawdownAmount;
        private readonly double _safetyNet;
        private readonly double _consistencyLimit = 0.30;
        private readonly Action<string> _log;

        private double _highestNLV;
        private double _totalCycleProfit;
        private double _bestDayProfit;
        private DateTime _bestDayDate;
        private bool _thresholdLocked;
        private double _currentNLV;
        private bool _breachAlertSent;

        private RollingStats _dailyProfitStats;

        public ApexRiskManager(double accountSize, double drawdownAmount, double safetyNet, Action<string> log)
        {
            _accountSize = accountSize;
            _drawdownAmount = drawdownAmount;
            _safetyNet = safetyNet;
            _log = log;

            _highestNLV = accountSize;
            _totalCycleProfit = 0;
            _bestDayProfit = 0;
            _thresholdLocked = false;
            _dailyProfitStats = new RollingStats(30);
        }

        public void UpdateNLV(double currentNLV)
        {
            _currentNLV = currentNLV;

            if (currentNLV > _highestNLV)
            {
                _highestNLV = currentNLV;
            }

            double lockInLevel = _accountSize + _drawdownAmount + _safetyNet;
            if (!_thresholdLocked && _highestNLV >= lockInLevel)
            {
                _thresholdLocked = true;
                _log($"[APEX] Seuil de drawdown verrouillé à {_highestNLV:F2}$");
            }
        }

        public void UpdateDailyProfit(double dailyPnL)
        {
            _dailyProfitStats.Push(dailyPnL);
            _totalCycleProfit += dailyPnL;

            if (dailyPnL > _bestDayProfit)
            {
                _bestDayProfit = dailyPnL;
                _bestDayDate = DateTime.Today;
            }
        }

        public void ResetCycle()
        {
            _totalCycleProfit = 0;
            _bestDayProfit = 0;
            _highestNLV = _accountSize;
            _thresholdLocked = false;
            _breachAlertSent = false;
        }

        public ApexRiskSnapshot GetSnapshot()
        {
            double liquidationThreshold;

            if (!_thresholdLocked)
            {
                liquidationThreshold = _highestNLV - _drawdownAmount;
            }
            else
            {
                liquidationThreshold = _accountSize + _safetyNet;
            }

            double consistencyRatio = _totalCycleProfit > 0 
                ? _bestDayProfit / _totalCycleProfit 
                : 0;

            double riskMultiplier = 1.0;
            if (consistencyRatio > _consistencyLimit * 0.9)
            {
                riskMultiplier = 0.5;
            }

            bool isBreached = _currentNLV <= liquidationThreshold + 10;
            
            if (isBreached && !_breachAlertSent)
            {
                _breachAlertSent = true;
                _log($"[APEX] ⚠️ BREACH DETECTED: NLV={_currentNLV:F2} < Seuil={liquidationThreshold:F2}");
            }

            return new ApexRiskSnapshot
            {
                AccountSize = _accountSize,
                DrawdownAmount = _drawdownAmount,
                SafetyNet = _safetyNet,
                CurrentNLV = _currentNLV,
                HighestNLV = _highestNLV,
                LiquidationThreshold = liquidationThreshold,
                ThresholdLocked = _thresholdLocked,
                ConsistencyRatio = consistencyRatio,
                BestDayProfit = _bestDayProfit,
                TotalCycleProfit = _totalCycleProfit,
                RiskMultiplier = riskMultiplier,
                IsBreached = isBreached,
                LastAlert = _breachAlertSent ? "BREACH" : ""
            };
        }

        public double GetMaxAllowedSLDistance(double currentPrice, double startOfDayProfit, bool isLong)
        {
            if (startOfDayProfit <= 0) return double.MaxValue;

            double maxAdverseExcursion = startOfDayProfit * 0.30;
            return maxAdverseExcursion;
        }

        public void Reset()
        {
            _highestNLV = _accountSize;
            _thresholdLocked = false;
            _breachAlertSent = false;
            _dailyProfitStats.Reset();
        }
    }
}