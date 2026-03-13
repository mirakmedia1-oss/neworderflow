// M8_AutoAnalyzer.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace NinjaTrader.NinjaScript.Indicators
{
    public enum ErrorPattern
    {
        None,
        LossInRange,
        LossOutsideKillzone,
        SLTooTight,
        SLTooWide,
        PullbackTooDeep,
        PullbackTooShallow,
        ConvictionTooLow,
        HighScoreLoss,
        ApexConstrainedLoss,
    }

    public struct TradeRecord
    {
        public int TradeId;
        public DateTime EntryTime;
        public DateTime ExitTime;
        public string Direction;
        public double EntryPrice;
        public double ExitPrice;
        public double SLPrice;
        public double TargetPrice;
        public double PnLTicks;
        public double PnLDollars;
        public double Score;
        public string Reason;
        public string Trend;
        public double PullbackDepth;
        public double PullbackPct;
        public bool InKillzone;
        public bool ApexConstrained;
        public double MAE;
        public double MFE;
        public double Efficiency => MFE > 0 ? PnLTicks / MFE : 0;
        public int BarsHeld;
    }

    public struct CriterionStats
    {
        public string Name;
        public int Occurrences;
        public int Wins;
        public double SumPnL;
        public double WinRate => Occurrences > 0 ? (double)Wins / Occurrences : 0;
        public double AvgPnL => Occurrences > 0 ? SumPnL / Occurrences : 0;
        public double EdgeScore => WinRate * AvgPnL;
    }

    public sealed class AutoAnalyzer
    {
        private readonly string _symbol;
        private readonly double _tickSize;
        private readonly double _tickValue;
        private readonly string _csvPath;
        private readonly string _statsPath;
        private readonly Action<string> _log;

        private List<TradeRecord> _history = new List<TradeRecord>(500);
        private Dictionary<string, CriterionStats> _criteria = new Dictionary<string, CriterionStats>();
        private Dictionary<ErrorPattern, int> _errorCounts = new Dictionary<ErrorPattern, int>();

        private TradeRecord? _currentTrade;
        private double _currentMAE, _currentMFE;
        private int _currentBars;
        private double _lastLiveScore;

        private int _todayTrades, _todayWins;
        private double _todayPnL;
        private DateTime _sessionDate = DateTime.MinValue;

        public AutoAnalyzer(string symbol, double tickSize, double tickValue, Action<string> log)
        {
            _symbol = symbol;
            _tickSize = tickSize;
            _tickValue = tickValue;
            _log = log;

            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "GoldOrderFlow", "Analysis", symbol);
            Directory.CreateDirectory(dir);
            
            _csvPath = Path.Combine(dir, $"trades_{DateTime.Now:yyyyMMdd}.csv");
            _statsPath = Path.Combine(dir, "criteria_stats.csv");

            InitCSV();
            LoadHistory();
        }

        private void InitCSV()
        {
            if (File.Exists(_csvPath)) return;
            
            var header = "TradeId,EntryTime,ExitTime,Direction,Entry,Exit,SL,Target,PnLTicks,PnLDollars," +
                        "Score,Reason,Trend,PullbackDepth,PullbackPct,InKillzone,ApexConstrained,MAE,MFE,BarsHeld\n";
            File.WriteAllText(_csvPath, header);
        }

        private void LoadHistory()
        {
            if (!File.Exists(_csvPath)) return;
            
            try
            {
                var lines = File.ReadAllLines(_csvPath).Skip(1);
                foreach (var line in lines)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    
                    var parts = line.Split(',');
                    if (parts.Length < 20) continue;

                    var t = new TradeRecord
                    {
                        TradeId = int.Parse(parts[0]),
                        EntryTime = DateTime.Parse(parts[1]),
                        ExitTime = DateTime.Parse(parts[2]),
                        Direction = parts[3],
                        EntryPrice = double.Parse(parts[4]),
                        ExitPrice = double.Parse(parts[5]),
                        SLPrice = double.Parse(parts[6]),
                        TargetPrice = double.Parse(parts[7]),
                        PnLTicks = double.Parse(parts[8]),
                        PnLDollars = double.Parse(parts[9]),
                        Score = double.Parse(parts[10]),
                        Reason = parts[11],
                        Trend = parts[12],
                        PullbackDepth = double.Parse(parts[13]),
                        PullbackPct = double.Parse(parts[14]),
                        InKillzone = bool.Parse(parts[15]),
                        ApexConstrained = bool.Parse(parts[16]),
                        MAE = double.Parse(parts[17]),
                        MFE = double.Parse(parts[18]),
                        BarsHeld = int.Parse(parts[19])
                    };
                    
                    _history.Add(t);
                    UpdateCriteriaStats(t);
                }
                
                _log($"[M8] Historique chargé: {_history.Count} trades");
            }
            catch (Exception ex)
            {
                _log($"[M8] Erreur chargement: {ex.Message}");
            }
        }

        public void OnTradeEntry(string direction, double entryPrice, double slPrice, double targetPrice,
                                  double score, string reason, string trend, double pullbackDepth,
                                  double pullbackPct, bool inKillzone, bool apexConstrained)
        {
            _currentTrade = new TradeRecord
            {
                TradeId = _history.Count + 1,
                EntryTime = DateTime.Now,
                Direction = direction,
                EntryPrice = entryPrice,
                SLPrice = slPrice,
                TargetPrice = targetPrice,
                Score = score,
                Reason = reason,
                Trend = trend,
                PullbackDepth = pullbackDepth,
                PullbackPct = pullbackPct,
                InKillzone = inKillzone,
                ApexConstrained = apexConstrained
            };
            
            _currentMAE = 0;
            _currentMFE = 0;
            _currentBars = 0;
        }

        public void UpdateLiveScore(double currentScore)
        {
            _lastLiveScore = currentScore;
        }

        public void OnTradeTick(double currentPrice)
        {
            if (!_currentTrade.HasValue) return;

            double pnlTicks = _currentTrade.Value.Direction == "BUY"
                ? (currentPrice - _currentTrade.Value.EntryPrice) / _tickSize
                : (_currentTrade.Value.EntryPrice - currentPrice) / _tickSize;

            if (pnlTicks < _currentMAE) _currentMAE = pnlTicks;
            if (pnlTicks > _currentMFE) _currentMFE = pnlTicks;
        }

        public void OnBarClose()
        {
            if (_currentTrade.HasValue) _currentBars++;
        }

        public void OnTradeExit(double exitPrice)
        {
            if (!_currentTrade.HasValue) return;

            var t = _currentTrade.Value;
            t.ExitTime = DateTime.Now;
            t.ExitPrice = exitPrice;
            t.PnLTicks = t.Direction == "BUY"
                ? (exitPrice - t.EntryPrice) / _tickSize
                : (t.EntryPrice - exitPrice) / _tickSize;
            t.PnLDollars = t.PnLTicks * _tickValue;
            t.MAE = _currentMAE;
            t.MFE = _currentMFE;
            t.BarsHeld = _currentBars;

            _history.Add(t);
            UpdateCriteriaStats(t);
            DetectErrorPatterns(t);
            UpdateSessionStats(t);
            AppendToCSV(t);

            bool win = t.PnLTicks > 0;
            _log($"[M8] Trade #{t.TradeId} {t.Direction} {(win ? "WIN" : "LOSS")} " +
                 $"P&L={t.PnLTicks:+0.0;-0.0}t Score={t.Score:F1} {t.Reason}");

            _currentTrade = null;
        }

        private void UpdateCriteriaStats(TradeRecord t)
        {
            var tokens = ParseReasonTokens(t.Reason);
            
            foreach (var token in tokens)
            {
                if (!_criteria.TryGetValue(token, out var s))
                    s = new CriterionStats { Name = token };

                s.Occurrences++;
                if (t.PnLTicks > 0) s.Wins++;
                s.SumPnL += t.PnLTicks;
                _criteria[token] = s;
            }
        }

        private List<string> ParseReasonTokens(string reason)
        {
            var tokens = new List<string>();
            var parts = reason.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            
            foreach (var p in parts)
            {
                if (p.Contains("+") || p.Contains("-") || p.Contains("APEX"))
                    tokens.Add(p);
            }
            
            return tokens;
        }

        private void DetectErrorPatterns(TradeRecord t)
        {
            if (t.PnLTicks >= 0) return;

            double slDist = Math.Abs(t.EntryPrice - t.SLPrice) / _tickSize;

            if (t.Trend.Contains("Range") || (t.PullbackPct > 0.6 && t.PullbackPct < 0.8))
                IncrementError(ErrorPattern.LossInRange);

            if (!t.InKillzone)
                IncrementError(ErrorPattern.LossOutsideKillzone);

            if (slDist > 0 && Math.Abs(t.MAE) > slDist * 2)
                IncrementError(ErrorPattern.SLTooTight);

            if (t.MFE > 0 && t.Efficiency < 0.4)
                IncrementError(ErrorPattern.SLTooWide);

            if (t.PullbackPct > 0.8)
                IncrementError(ErrorPattern.PullbackTooDeep);

            if (t.PullbackPct < 0.2)
                IncrementError(ErrorPattern.PullbackTooShallow);

            if (t.Score < 6)
                IncrementError(ErrorPattern.ConvictionTooLow);

            if (t.Score > 8)
                IncrementError(ErrorPattern.HighScoreLoss);

            if (t.ApexConstrained)
                IncrementError(ErrorPattern.ApexConstrainedLoss);
        }

        private void IncrementError(ErrorPattern pattern)
        {
            if (!_errorCounts.ContainsKey(pattern))
                _errorCounts[pattern] = 0;
            _errorCounts[pattern]++;
        }

        private void UpdateSessionStats(TradeRecord t)
        {
            if (t.ExitTime.Date != _sessionDate.Date)
            {
                _todayTrades = 0;
                _todayWins = 0;
                _todayPnL = 0;
                _sessionDate = t.ExitTime;
            }

            _todayTrades++;
            if (t.PnLTicks > 0) _todayWins++;
            _todayPnL += t.PnLDollars;
        }

        private void AppendToCSV(TradeRecord t)
        {
            try
            {
                string line = $"{t.TradeId},{t.EntryTime:yyyy-MM-dd HH:mm:ss},{t.ExitTime:yyyy-MM-dd HH:mm:ss}," +
                              $"{t.Direction},{t.EntryPrice:F2},{t.ExitPrice:F2},{t.SLPrice:F2},{t.TargetPrice:F2}," +
                              $"{t.PnLTicks:F2},{t.PnLDollars:F2},{t.Score:F1},{t.Reason},{t.Trend}," +
                              $"{t.PullbackDepth:F2},{t.PullbackPct:F3},{t.InKillzone},{t.ApexConstrained}," +
                              $"{t.MAE:F2},{t.MFE:F2},{t.BarsHeld}\n";
                File.AppendAllText(_csvPath, line);
            }
            catch { }
        }

        public string GetDashboardSummary()
        {
            var sb = new StringBuilder();

            sb.AppendLine($"Aujourd'hui: {_todayTrades}t WR={(_todayTrades > 0 ? _todayWins * 100 / _todayTrades : 0)}% P&L={_todayPnL:+0;-#}$");

            if (_currentTrade.HasValue)
            {
                sb.AppendLine($"Trade: {_currentTrade.Value.Direction} MAE={_currentMAE:+0.0;-0.0}t MFE={_currentMFE:+0.0}t");
                sb.AppendLine($"Score: {_lastLiveScore:F1}");
            }

            var top = _criteria.Values
                .Where(c => c.Occurrences >= 3)
                .OrderByDescending(c => c.WinRate)
                .FirstOrDefault();
                
            if (top.Name != null)
                sb.AppendLine($"Top: {top.Name} WR={top.WinRate:P0} (n={top.Occurrences})");

            var worst = _errorCounts.OrderByDescending(kv => kv.Value).FirstOrDefault();
            if (worst.Value >= 3)
                sb.AppendLine($"⚠️ {worst.Key} x{worst.Value}");

            string rec = GetRecommendation();
            if (!string.IsNullOrEmpty(rec))
                sb.AppendLine($"💡 {rec}");

            return sb.ToString();
        }

        private string GetRecommendation()
        {
            if (_history.Count < 10) return "";

            if (_errorCounts.TryGetValue(ErrorPattern.SLTooTight, out int tight) && tight >= 3)
                return "SL trop serré → Augmenter marge";

            if (_errorCounts.TryGetValue(ErrorPattern.PullbackTooDeep, out int deep) && deep >= 3)
                return "Pullbacks trop profonds → Entrer plus tôt";

            if (_errorCounts.TryGetValue(ErrorPattern.LossOutsideKillzone, out int kz) && kz >= 3)
                return "Pertes hors killzone → Activer filtre KZ";

            if (_errorCounts.TryGetValue(ErrorPattern.ApexConstrainedLoss, out int apex) && apex >= 3)
                return "Contraintes Apex → Réduire sizing ou attendre plus de profit journalier";

            return "";
        }

        public void SaveCriteriaStats()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("Criterion,Occurrences,Wins,WinRate,AvgPnL,EdgeScore");
                
                foreach (var c in _criteria.Values.OrderByDescending(x => x.EdgeScore))
                {
                    sb.AppendLine($"{c.Name},{c.Occurrences},{c.Wins},{c.WinRate:F3},{c.AvgPnL:F2},{c.EdgeScore:F3}");
                }
                
                File.WriteAllText(_statsPath, sb.ToString());
            }
            catch { }
        }

        public bool HasActiveTrade => _currentTrade.HasValue;
        public double CurrentMAE => _currentMAE;
        public double CurrentMFE => _currentMFE;
        public (int trades, int wins, double pnl) TodayStats => (_todayTrades, _todayWins, _todayPnL);
    }
}