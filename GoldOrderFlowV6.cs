// GoldOrderFlowV6.cs
#region Using declarations
using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using System.Windows.Media;
using NinjaTrader.Cbi;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.Indicators;
using SharpDX;
using SharpDX.Direct2D1;
using SharpDX.DirectWrite;
#endregion

namespace NinjaTrader.NinjaScript.Indicators
{
    public class GoldOrderFlowV6 : Indicator
    {
        private MacroService _m1;
        private DOMEngine _domEngine;
        private FeatureEnginePullback _m2;
        private PullbackHunterEngine _m3;
        private AutoAnalyzer _m8;
        private ApexRiskManager _apexRisk;

        private PullbackAnalysis _lastAnalysis;
        private MacroSnapshot _lastMacro;
        private ApexRiskSnapshot _lastApex;

        private GoldInstrumentProfile.GoldType _instrumentType;
        private GoldInstrumentProfile.AssetFamily _assetFamily;
        private double _tickSize;
        private double _tickValue;
        private string _symbol;
        private bool _isGold;

        private double _startOfDayProfit;
        private DateTime _lastMacroRefresh = DateTime.MinValue;
        private DateTime _lastApexCheck = DateTime.MinValue;
        private double _sessionStartNLV;

        private SharpDX.DirectWrite.Factory _dwFactory;
        private TextFormat _tfNormal;
        private TextFormat _tfBold;
        private TextFormat _tfSmall;
        private TextFormat _tfTitle;
        private bool _tfReady;
        private float _panelX, _panelY;
        private float _panelWidth = 520;
        private float _panelHeight = 820;

        private double _glowPulse = 0.0;
        private double _glowDir = 1.0;

        #region Parameters
        [NinjaScriptProperty]
        [Display(Name = "Macro Enabled", Order = 0, GroupName = "0-Macro")]
        public bool MacroEnabled { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Dom Enabled", Order = 1, GroupName = "1-DOM")]
        public bool DomEnabled { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Wall Threshold", Order = 2, GroupName = "1-DOM")]
        public int WallThreshold { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Score Min Signal", Order = 1, GroupName = "2-Signal")]
        public double ScoreMinSignal { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Max Contracts", Order = 2, GroupName = "2-Signal")]
        public int MaxContracts { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Min Pullback Ticks", Order = 3, GroupName = "2-Signal")]
        public int MinPullbackTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Min Trend Ticks", Order = 4, GroupName = "2-Signal")]
        public int MinTrendTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Apex Account Size", Order = 1, GroupName = "3-Apex")]
        public double ApexAccountSize { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Apex Drawdown Amount", Order = 2, GroupName = "3-Apex")]
        public double ApexDrawdownAmount { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Apex Safety Net", Order = 3, GroupName = "3-Apex")]
        public double ApexSafetyNet { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Debug Logs", Order = 1, GroupName = "4-Debug")]
        public bool DebugLogs { get; set; }
        #endregion

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "Gold Order Flow v6 - Pullback Hunter avec Apex Protections";
                Name = "GoldOrderFlowV6";

                MacroEnabled = true;
                DomEnabled = true;
                WallThreshold = 200;
                ScoreMinSignal = 6.0;
                MaxContracts = 2;
                MinPullbackTicks = 5;
                MinTrendTicks = 15;
                ApexAccountSize = 50000;
                ApexDrawdownAmount = 2500;
                ApexSafetyNet = 100;
                DebugLogs = false;

                IsOverlay = false;
                DisplayInDataBox = true;
                DrawOnPricePanel = false;
            }
            else if (State == State.Configure)
            {
                _symbol = Instrument != null ? Instrument.MasterInstrument.Name : "GC";
                _instrumentType = GoldInstrumentProfile.Detect(_symbol);
                _assetFamily = GoldInstrumentProfile.GetFamily(_instrumentType);
                _tickSize = GoldInstrumentProfile.GetTickSize(_instrumentType);
                _tickValue = GoldInstrumentProfile.GetTickValue(_instrumentType);
                _isGold = _assetFamily == GoldInstrumentProfile.AssetFamily.Gold;

                if (DomEnabled)
                    SubscribeToRealtimeData(RealtimeDataType.MarketDepth);
            }
            else if (State == State.DataLoaded)
            {
                try
                {
                    _dwFactory = new SharpDX.DirectWrite.Factory();
                    _tfNormal = new TextFormat(_dwFactory, "Consolas", 9f);
                    _tfBold = new TextFormat(_dwFactory, "Consolas", 11f) { FontWeight = FontWeight.Bold };
                    _tfSmall = new TextFormat(_dwFactory, "Consolas", 8f);
                    _tfTitle = new TextFormat(_dwFactory, "Consolas", 12f) { FontWeight = FontWeight.Bold };
                    _tfReady = true;
                }
                catch { _tfReady = false; }

                if (MacroEnabled && _isGold)
                {
                    _m1 = new MacroService(_symbol, msg => Print(msg));
                    _ = Task.Run(async () => await _m1.RefreshAsync());
                }

                _domEngine = new DOMEngine
                {
                    TickSize = _tickSize,
                    WallThresh = WallThreshold,
                    WallDistTk = 10.0,
                    IceTolTk = 3.0,
                    IceMinR = 3,
                    Imb2x = 2.0f,
                    Imb3x = 3.0f,
                    Imb10 = 2.0f,
                    SpDistTk = 10.0,
                    SpTol = 1.2,
                    LadN = 3,
                    StkMin = 3,
                    StkRatio = 3.0f,
                    DiagMin = 3,
                    AbsDeltaMaxPct = 0.15f,
                    WarnLog = msg => Print($"[DOM] {msg}")
                };

                _m2 = new FeatureEnginePullback(_tickSize, _tickValue);
                _m3 = new PullbackHunterEngine(_m2, _domEngine, _tickSize, _tickValue,
                                               MinPullbackTicks, MinTrendTicks);

                _m8 = new AutoAnalyzer(_symbol, _tickSize, _tickValue, msg => Print(msg));

                _apexRisk = new ApexRiskManager(ApexAccountSize, ApexDrawdownAmount, 
                                                  ApexSafetyNet, msg => Print($"[APEX] {msg}"));

                _sessionStartNLV = GetAccountNLV();

                Print($"[GOF] Initialisé - {_symbol} Tick={_tickSize} Value={_tickValue} Macro={MacroEnabled && _isGold}");
                Print($"[APEX] Compte: {ApexAccountSize}$ Drawdown: {ApexDrawdownAmount}$");
            }
            else if (State == State.Terminated)
            {
                try
                {
                    _tfNormal?.Dispose();
                    _tfBold?.Dispose();
                    _tfSmall?.Dispose();
                    _tfTitle?.Dispose();
                    _dwFactory?.Dispose();
                    _tfReady = false;
                }
                catch { }

                if (DomEnabled)
                    UnsubscribeFromRealtimeData(RealtimeDataType.MarketDepth);

                _m8?.SaveCriteriaStats();
            }
        }

        protected override void OnMarketDepth(MarketDepthEventArgs e)
        {
            if (DomEnabled && _domEngine != null)
            {
                bool isBid = e.MarketDataType == MarketDataType.Bid;
                _domEngine.OnMarketDepth(e.Price, (int)e.Volume, isBid);
            }
        }

        protected override void OnMarketData(MarketDataEventArgs e)
        {
            if (e.MarketDataType == MarketDataType.Last)
            {
                double price = Math.Round(e.Price / _tickSize) * _tickSize;
                bool isBuy = e.Price >= e.Ask;

                _m2?.OnTrade(price, (long)e.Volume, isBuy);
                _m8?.OnTradeTick(price);
            }
        }

        protected override void OnBarUpdate()
        {
            if (CurrentBar < 20) return;

            _glowPulse += _glowDir * 0.035;
            if (_glowPulse >= 1.0) { _glowPulse = 1.0; _glowDir = -1.0; }
            else if (_glowPulse <= 0.0) { _glowPulse = 0.0; _glowDir = 1.0; }

            if (MacroEnabled && _isGold && _m1 != null && 
                (DateTime.UtcNow - _lastMacroRefresh).TotalMinutes >= 5)
            {
                _lastMacroRefresh = DateTime.UtcNow;
                _ = Task.Run(async () => await _m1.RefreshAsync());
            }

            if (_m1 != null)
                _lastMacro = _m1.GetSnapshot();

            if ((DateTime.UtcNow - _lastApexCheck).TotalSeconds >= 5)
            {
                _lastApexCheck = DateTime.UtcNow;
                
                double currentNLV = GetAccountNLV();
                double dailyPnL = currentNLV - _sessionStartNLV;
                
                _apexRisk?.UpdateNLV(currentNLV);
                _apexRisk?.UpdateDailyProfit(dailyPnL);
                _lastApex = _apexRisk?.GetSnapshot() ?? default;
                
                _startOfDayProfit = Math.Max(0, dailyPnL);
            }

            double closedDelta = _m2?.Delta.BarDelta ?? 0;
            double closedVol = Volume[0];

            _m2?.OnBarClose(closedDelta, closedVol, High[0], Low[0], Open[0], Close[0],
                            _domEngine?.Snap.StackedBullDOM ?? false,
                            _domEngine?.Snap.StackedBearDOM ?? false,
                            CurrentBar);

            if (_domEngine != null)
            {
                _domEngine.ComputeSnapshot(Close[0], CurrentBar, closedDelta, closedVol,
                                           0, 0, 0, 0);
            }

            _m3?.UpdateTrend(Close[0]);
            _lastAnalysis = _m3?.Analyze(Close[0], _startOfDayProfit) ?? default;

            _m8?.OnBarClose();
            _m8?.UpdateLiveScore(_lastAnalysis.ConvictionScore);

            if (_lastAnalysis.IsEndOfPullback && 
                _lastAnalysis.ConvictionScore >= ScoreMinSignal &&
                !_lastApex.IsBreached)
            {
                double riskMult = _lastApex.RiskMultiplier;
                int adjustedQty = (int)Math.Max(1, Math.Ceiling(CalculateQty(_lastAnalysis.ConvictionScore) * riskMult));
                
                TriggerSignal(_lastAnalysis, adjustedQty);
            }

            if (DebugLogs && _lastAnalysis.IsPullbackDetected)
            {
                Print($"[PULLBACK] Trend={_lastAnalysis.Trend} Depth={_lastAnalysis.PullbackDepthTicks:F1}t " +
                      $"Pct={_lastAnalysis.PullbackPct:P0} Conv={_lastAnalysis.ConvictionScore:F1} " +
                      $"End={_lastAnalysis.IsEndOfPullback} ApexConst={_lastAnalysis.ApexConstrained}");
            }
        }

        private void TriggerSignal(PullbackAnalysis analysis, int adjustedQty)
        {
            string dir = analysis.Trend == TrendDirection.Bull ? "BUY" : "SELL";

            _m8?.OnTradeEntry(dir, analysis.EntryPrice, analysis.StopLossPrice, analysis.TargetPrice,
                              analysis.ConvictionScore, analysis.Reason,
                              analysis.Trend.ToString(), analysis.PullbackDepthTicks,
                              analysis.PullbackPct, true, analysis.ApexConstrained);

            GOFSignalBus.Emit(new GOFSignalBus.SignalPacket
            {
                Direction = dir,
                EntryPrice = analysis.EntryPrice,
                SLPrice = analysis.StopLossPrice,
                TPPrice = analysis.TargetPrice,
                Score = analysis.ConvictionScore,
                Qty = adjustedQty,
                EmittedMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Reason = analysis.Reason,
                ApexConstrained = analysis.ApexConstrained,
                IsNew = true
            });

            if (dir == "BUY")
                Draw.ArrowUp(this, "SIG_" + CurrentBar, false, 0, Low[0] - 5 * _tickSize, Brushes.LimeGreen);
            else
                Draw.ArrowDown(this, "SIG_" + CurrentBar, false, 0, High[0] + 5 * _tickSize, Brushes.OrangeRed);

            string scoreText = analysis.ConvictionScore.ToString("F1") + (analysis.ApexConstrained ? " ⚠️" : "");
            
            Draw.Text(this, "SCORE_" + CurrentBar, false, scoreText, 0,
                dir == "BUY" ? Low[0] - 10 * _tickSize : High[0] + 10 * _tickSize, 0,
                analysis.ApexConstrained ? Brushes.Orange : (dir == "BUY" ? Brushes.Cyan : Brushes.Magenta),
                new SimpleFont("Consolas", 9), TextAlignment.Center, Brushes.Transparent, Brushes.Transparent, 0);

            Draw.Line(this, "SL_" + CurrentBar, false, 3, analysis.StopLossPrice, 0, analysis.StopLossPrice,
                analysis.ApexConstrained ? Brushes.Orange : Brushes.Red, DashStyleHelper.Dash, 1);
            Draw.Line(this, "TP_" + CurrentBar, false, 3, analysis.TargetPrice, 0, analysis.TargetPrice,
                Brushes.LimeGreen, DashStyleHelper.Dash, 1);

            Print($"[SIGNAL] {dir} @ {analysis.EntryPrice:F2} | SL={analysis.StopLossPrice:F2} " +
                  $"TP={analysis.TargetPrice:F2} Score={analysis.ConvictionScore:F1} Qty={adjustedQty} " +
                  $"ApexConst={analysis.ApexConstrained}");
        }

        private int CalculateQty(double score)
        {
            if (score >= 8) return Math.Min(2, MaxContracts);
            return 1;
        }

        private double GetAccountNLV()
        {
            try
            {
                return Account.Get(AccountItem.NetLiquidation, Currency.UsDollar);
            }
            catch
            {
                return ApexAccountSize;
            }
        }

        protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
        {
            base.OnRender(chartControl, chartScale);
            if (ChartControl == null || !_tfReady || _domEngine == null) return;

            var rc = ChartControl.ClientRectangle;
            _panelX = rc.Left + 12;
            _panelY = rc.Top + 12;

            using (var bgBrush = new SolidColorBrush(RenderTarget, new Color4(0.02f, 0.02f, 0.06f, 0.92f)))
                RenderTarget.FillRectangle(new RectangleF(_panelX - 5, _panelY - 5, _panelWidth, _panelHeight), bgBrush);

            float gp = (float)_glowPulse;
            Color4 borderColor = _lastApex.IsBreached 
                ? new Color4(1f, 0.2f, 0.2f, 0.7f + gp * 0.3f)
                : new Color4(0.3f, 0.6f, 1f, 0.5f + gp * 0.3f);
                
            using (var borderBrush = new SolidColorBrush(RenderTarget, borderColor))
                RenderTarget.DrawRectangle(new RectangleF(_panelX - 5, _panelY - 5, _panelWidth, _panelHeight), borderBrush, 1.5f);

            using (var goldBrush = new SolidColorBrush(RenderTarget, new Color4(1f, 0.84f, 0f, 1f)))
                RenderTarget.DrawText("🏆 GOLD ORDER FLOW v6", _tfTitle,
                    new RectangleF(_panelX, _panelY, _panelWidth - 10, 25), goldBrush);
            _panelY += 25;

            using (var sepBrush = new SolidColorBrush(RenderTarget, new Color4(0.3f, 0.3f, 0.5f, 0.7f)))
                RenderTarget.FillRectangle(new RectangleF(_panelX, _panelY, _panelWidth - 10, 1), sepBrush);
            _panelY += 8;

            using (var apexBrush = new SolidColorBrush(RenderTarget, 
                _lastApex.IsBreached ? new Color4(1f, 0.3f, 0.3f, 1f) : new Color4(1f, 0.5f, 0f, 1f)))
                RenderTarget.DrawText("🛡️ APEX RISK", _tfBold,
                    new RectangleF(_panelX, _panelY, _panelWidth - 10, 18), apexBrush);
            _panelY += 18;

            if (_lastApex.AccountSize > 0)
            {
                string nlvColor = _lastApex.IsBreached ? "🔴" : 
                                  (_lastApex.CurrentNLV <= _lastApex.LiquidationThreshold + 50 ? "🟡" : "🟢");
                
                DrawRow("NLV", $"{nlvColor} {_lastApex.CurrentNLV:F0}$", 
                    _lastApex.IsBreached ? new Color4(1f, 0.3f, 0.3f, 1f) : new Color4(0.7f, 1f, 0.7f, 1f));
                
                DrawRow("Seuil", $"{_lastApex.LiquidationThreshold:F0}$", 
                    _lastApex.ThresholdLocked ? new Color4(0.3f, 1f, 0.3f, 1f) : new Color4(1f, 0.7f, 0.3f, 1f));
                
                DrawRow("Consistency", $"{_lastApex.ConsistencyRatio:P1}", 
                    _lastApex.ConsistencyRatio > 0.27 ? new Color4(1f, 0.3f, 0.3f, 1f) :
                    _lastApex.ConsistencyRatio > 0.20 ? new Color4(1f, 0.7f, 0.3f, 1f) :
                    new Color4(0.3f, 1f, 0.3f, 1f));
                
                DrawRow("Risk Mult", $"{_lastApex.RiskMultiplier:F2}x", 
                    _lastApex.RiskMultiplier < 1.0 ? new Color4(1f, 0.7f, 0.3f, 1f) : new Color4(0.3f, 1f, 0.3f, 1f));
            }

            _panelY += 5;
            using (var sepBrush = new SolidColorBrush(RenderTarget, new Color4(0.3f, 0.3f, 0.5f, 0.7f)))
                RenderTarget.FillRectangle(new RectangleF(_panelX, _panelY, _panelWidth - 10, 1), sepBrush);
            _panelY += 8;

            if (MacroEnabled && _isGold)
            {
                using (var macroBrush = new SolidColorBrush(RenderTarget, new Color4(0.3f, 0.8f, 1f, 1f)))
                    RenderTarget.DrawText("🌍 MACRO", _tfBold,
                        new RectangleF(_panelX, _panelY, _panelWidth - 10, 18), macroBrush);
                _panelY += 18;

                if (_lastMacro.IsValid)
                {
                    DrawRow("DXY", $"{_lastMacro.DXY_Price:F2} (Z={_lastMacro.DXY_ZScore:+0.00;-0.00})",
                        _lastMacro.DXY_ZScore < -1 ? new Color4(0.3f, 1f, 0.3f, 1f) :
                        _lastMacro.DXY_ZScore > 1 ? new Color4(1f, 0.3f, 0.3f, 1f) :
                        new Color4(0.7f, 0.7f, 0.7f, 1f));

                    DrawRow("Silver", $"{_lastMacro.Silver_Price:F2} (Z={_lastMacro.Silver_ZScore:+0.00;-0.00})",
                        _lastMacro.Silver_ZScore > 1 ? new Color4(0.3f, 1f, 0.3f, 1f) :
                        _lastMacro.Silver_ZScore < -1 ? new Color4(1f, 0.3f, 0.3f, 1f) :
                        new Color4(0.7f, 0.7f, 0.7f, 1f));

                    DrawRow("US10Y", $"{_lastMacro.US10Y_Yield:F2}% (Z={_lastMacro.US10Y_ZScore:+0.00;-0.00})",
                        _lastMacro.US10Y_ZScore < -1 ? new Color4(0.3f, 1f, 0.3f, 1f) :
                        _lastMacro.US10Y_ZScore > 1 ? new Color4(1f, 0.3f, 0.3f, 1f) :
                        new Color4(0.7f, 0.7f, 0.7f, 1f));

                    DrawRow("SPX", $"{_lastMacro.SPX_Price:F0} (Z={_lastMacro.SPX_ZScore:+0.00;-0.00})",
                        _lastMacro.SPX_ZScore > 1 ? new Color4(0.3f, 1f, 0.3f, 1f) :
                        _lastMacro.SPX_ZScore < -1 ? new Color4(1f, 0.3f, 0.3f, 1f) :
                        new Color4(0.7f, 0.7f, 0.7f, 1f));
                }
                else
                {
                    DrawRow("Statut", "En attente...", new Color4(0.7f, 0.7f, 0.7f, 1f));
                }

                _panelY += 5;
                using (var sepBrush = new SolidColorBrush(RenderTarget, new Color4(0.3f, 0.3f, 0.5f, 0.7f)))
                    RenderTarget.FillRectangle(new RectangleF(_panelX, _panelY, _panelWidth - 10, 1), sepBrush);
                _panelY += 8;
            }

            using (var pbBrush = new SolidColorBrush(RenderTarget, new Color4(0.5f, 0.8f, 1f, 1f)))
                RenderTarget.DrawText("📊 PULLBACK", _tfBold,
                    new RectangleF(_panelX, _panelY, _panelWidth - 10, 18), pbBrush);
            _panelY += 18;

            if (_lastAnalysis.Trend != TrendDirection.None)
            {
                string trendStr = _lastAnalysis.Trend == TrendDirection.Bull ? "▲ BULL" : "▼ BEAR";
                Color4 trendColor = _lastAnalysis.Trend == TrendDirection.Bull ?
                    new Color4(0.3f, 1f, 0.3f, 1f) : new Color4(1f, 0.4f, 0.3f, 1f);
                DrawRow("Tendance", trendStr, trendColor);

                if (_lastAnalysis.IsPullbackDetected)
                {
                    Color4 depthColor = _lastAnalysis.PullbackPct < 0.3 ? new Color4(1f, 0.9f, 0.1f, 1f) :
                                       _lastAnalysis.PullbackPct < 0.6 ? new Color4(0.3f, 1f, 0.3f, 1f) :
                                       new Color4(1f, 0.4f, 0.3f, 1f);

                    DrawRow("Profondeur", $"{_lastAnalysis.PullbackDepthTicks:F0}t ({_lastAnalysis.PullbackPct:P0})", depthColor);

                    Color4 convColor = _lastAnalysis.ConvictionScore >= 7 ?
                        new Color4(0.3f, 1f, 0.3f, 1f) :
                        _lastAnalysis.ConvictionScore >= 5 ?
                            new Color4(1f, 0.9f, 0.1f, 1f) :
                            new Color4(1f, 0.4f, 0.3f, 1f);

                    DrawRow("Conviction", $"{_lastAnalysis.ConvictionScore:F1}/10", convColor);
                    DrawRow("Raison", _lastAnalysis.Reason, new Color4(0.7f, 0.7f, 1f, 1f), wrap: true);

                    if (_lastAnalysis.IsEndOfPullback)
                    {
                        using (var signalBrush = new SolidColorBrush(RenderTarget, 
                            _lastAnalysis.ApexConstrained ? new Color4(1f, 0.6f, 0f, 0.7f + gp * 0.3f) 
                                                          : new Color4(0.3f, 1f, 0.8f, 0.7f + gp * 0.3f)))
                        {
                            RenderTarget.FillRectangle(new RectangleF(_panelX, _panelY - 2, _panelWidth - 10, 22), signalBrush);
                            
                            string signalText = _lastAnalysis.ApexConstrained 
                                ? "⚡ SIGNAL (APEX RESTREINT)" 
                                : "⚡ FIN DE PULLBACK";
                                
                            RenderTarget.DrawText(signalText, _tfBold,
                                new RectangleF(_panelX + 5, _panelY, _panelWidth - 20, 20), 
                                new SolidColorBrush(RenderTarget, new Color4(0f, 0f, 0f, 1f)));
                        }
                        _panelY += 22;
                    }

                    _panelY += 3;
                    DrawRow("Entrée", _lastAnalysis.EntryPrice.ToString("F2"), new Color4(0.3f, 1f, 0.3f, 1f));
                    
                    Color4 slColor = _lastAnalysis.ApexConstrained 
                        ? new Color4(1f, 0.6f, 0f, 1f) 
                        : new Color4(1f, 0.4f, 0.3f, 1f);
                    DrawRow("Stop Loss", _lastAnalysis.StopLossPrice.ToString("F2"), slColor);
                    
                    DrawRow("Target", _lastAnalysis.TargetPrice.ToString("F2"), new Color4(0.3f, 1f, 0.3f, 1f));

                    double risk = Math.Abs(_lastAnalysis.EntryPrice - _lastAnalysis.StopLossPrice) / _tickSize * _tickValue;
                    double reward = Math.Abs(_lastAnalysis.TargetPrice - _lastAnalysis.EntryPrice) / _tickSize * _tickValue;
                    double rr = risk > 0 ? reward / risk : 0;
                    DrawRow("R/R", $"1:{rr:F1}", rr >= 2 ? new Color4(0.3f, 1f, 0.3f, 1f) : new Color4(1f, 0.9f, 0.1f, 1f));
                }
                else
                {
                    DrawRow("Statut", "Pas de pullback", new Color4(0.7f, 0.7f, 0.7f, 1f));
                }
            }
            else
            {
                DrawRow("Statut", "En attente de tendance...", new Color4(0.7f, 0.7f, 0.7f, 1f));
            }

            _panelY += 5;
            using (var sepBrush = new SolidColorBrush(RenderTarget, new Color4(0.3f, 0.3f, 0.5f, 0.7f)))
                RenderTarget.FillRectangle(new RectangleF(_panelX, _panelY, _panelWidth - 10, 1), sepBrush);
            _panelY += 8;

            using (var domBrush = new SolidColorBrush(RenderTarget, new Color4(1f, 0.8f, 0.3f, 1f)))
                RenderTarget.DrawText("📈 DOM", _tfBold,
                    new RectangleF(_panelX, _panelY, _panelWidth - 10, 18), domBrush);
            _panelY += 18;

            var dom = _domEngine.Snap;
            if (dom.IsDataValid)
            {
                DrawRow("Bid/Ask", $"{dom.BidCount}/{dom.AskCount} niveaux", new Color4(0.7f, 0.7f, 1f, 1f));
                DrawRow("Ratio", dom.RatioGlobal.ToString("F2"), new Color4(0.7f, 1f, 0.7f, 1f));

                string wallInfo = "";
                if (dom.BidWallActive) wallInfo += $"BID {dom.BidWallVol} @ {dom.BidWallPrice:F2} ";
                if (dom.AskWallActive) wallInfo += $"ASK {dom.AskWallVol} @ {dom.AskWallPrice:F2}";
                DrawRow("Murs", string.IsNullOrEmpty(wallInfo) ? "---" : wallInfo,
                    dom.BidWallActive || dom.AskWallActive ? new Color4(1f, 0.9f, 0.1f, 1f) : new Color4(0.5f, 0.5f, 0.5f, 1f));

                string events = "";
                if (dom.IcebergBuy || dom.IcebergSell) events += "🧊 ICE ";
                if (dom.LadderSpoofBuy || dom.LadderSpoofSell) events += "⚠️ SPOOF ";
                if (dom.AbsorptionBullDOM || dom.AbsorptionBearDOM) events += "💧 ABS ";
                if (dom.StackedBullDOM || dom.StackedBearDOM) events += "📚 STK ";
                DrawRow("Events", string.IsNullOrEmpty(events) ? "---" : events,
                    !string.IsNullOrEmpty(events) ? new Color4(0.3f, 1f, 1f, 1f) : new Color4(0.5f, 0.5f, 0.5f, 1f));
            }
            else
            {
                DrawRow("DOM", "Données insuffisantes", new Color4(1f, 0.4f, 0.3f, 1f));
            }

            _panelY += 5;
            using (var sepBrush = new SolidColorBrush(RenderTarget, new Color4(0.3f, 0.3f, 0.5f, 0.7f)))
                RenderTarget.FillRectangle(new RectangleF(_panelX, _panelY, _panelWidth - 10, 1), sepBrush);
            _panelY += 8;

            using (var m8Brush = new SolidColorBrush(RenderTarget, new Color4(1f, 0.6f, 0.8f, 1f)))
                RenderTarget.DrawText("🔍 AUTO-ANALYSE", _tfBold,
                    new RectangleF(_panelX, _panelY, _panelWidth - 10, 18), m8Brush);
            _panelY += 18;

            if (_m8 != null)
            {
                string m8summary = _m8.GetDashboardSummary();
                var lines = m8summary.Split('\n');
                foreach (var line in lines)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    Color4 color = new Color4(0.8f, 0.8f, 0.8f, 1f);
                    if (line.Contains("WIN")) color = new Color4(0.3f, 1f, 0.3f, 1f);
                    if (line.Contains("LOSS")) color = new Color4(1f, 0.4f, 0.3f, 1f);
                    if (line.Contains("⚠️")) color = new Color4(1f, 0.9f, 0.1f, 1f);
                    if (line.Contains("💡")) color = new Color4(0.3f, 1f, 1f, 1f);

                    DrawRow("", line.Trim(), color);
                }
            }
        }

        private void DrawRow(string label, string value, Color4 color, bool wrap = false)
        {
            using (var brush = new SolidColorBrush(RenderTarget, color))
            {
                if (string.IsNullOrEmpty(label))
                {
                    RenderTarget.DrawText(value, _tfSmall, new RectangleF(_panelX + 10, _panelY, _panelWidth - 30, 18), brush);
                }
                else
                {
                    string text = $"{label,-12}: {value}";
                    RenderTarget.DrawText(text, _tfNormal, new RectangleF(_panelX, _panelY, _panelWidth - 10, wrap ? 30 : 18), brush);
                }
            }
            _panelY += wrap ? 22 : 18;
        }
    }
}