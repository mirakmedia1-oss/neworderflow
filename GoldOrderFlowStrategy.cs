// GoldOrderFlowStrategy.cs
#region Using declarations
using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using NinjaTrader.Cbi;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.Indicators;
using NinjaTrader.NinjaScript.Strategies;
#endregion

namespace NinjaTrader.NinjaScript.Strategies
{
    public enum TradingMode { AssistantOnly, AlertOnly, SemiAuto, FullAuto }
    public enum EntryOrderType { Market, Limit, LimitWithFallback }

    public class GoldOrderFlowStrategy : Strategy
    {
        // =====================================================================
        // ÉTAT INTERNE
        // =====================================================================
        private bool _inPosition;
        private bool _isLong;
        private double _entryPrice;
        private double _currentSL;
        private double _tpPrice;
        private int _entryQty;
        private bool _orderPending;
        private DateTime _lastOrderTime;
        private int _tradesToday;
        private DateTime _sessionDate = DateTime.MinValue;
        private double _tickValue = 10.0; // Sera mis à jour par le bus

        // Ordres Unmanaged
        private Order _entryOrder;
        private Order _stopOrder;
        private Order _targetOrder;

        // Limit fallback
        private Order _pendingLimitOrder;
        private DateTime _limitOrderSentAt;

        // SemiAuto
        private enum ConfirmState { Idle, WaitingEntryConfirm, WaitingTP1Confirm, WaitingTrailingConfirm }
        private ConfirmState _confirmState = ConfirmState.Idle;
        private DateTime _confirmSentAt;
        private GOFSignalBus.SignalPacket _pendingEntrySig;
        private int _pendingEntryQty;
        private double _scaleOutPct = 0.5;
        private bool _beApplied;
        private bool _tp1Hit;

        // Hard Breach Protection
        private bool _hardBreachTriggered;
        private bool _strategyKilled;
        private double _sessionStartNLV;
        private DateTime _lastNLVCheck = DateTime.MinValue;

        // Telegram
        private static readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

        #region Parameters
        [NinjaScriptProperty]
        [Display(Name = "Trading Mode", Order = 1, GroupName = "1-Mode")]
        public TradingMode Mode { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Entry Order Type", Order = 2, GroupName = "1-Mode")]
        public EntryOrderType EntryOrder { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Limit Offset Ticks", Order = 3, GroupName = "1-Mode")]
        public int LimitOffsetTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Limit Fallback Seconds", Order = 4, GroupName = "1-Mode")]
        public int LimitFallbackSeconds { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Max Contracts", Order = 5, GroupName = "1-Mode")]
        public int MaxContracts { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Max Trades/Day", Order = 6, GroupName = "1-Mode")]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Hard Breach Enabled", Order = 1, GroupName = "2-Safety")]
        public bool HardBreachEnabled { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Hard Breach NLV Threshold ($)", Order = 2, GroupName = "2-Safety")]
        public double HardBreachNLVThreshold { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Daily Loss Limit ($)", Order = 3, GroupName = "2-Safety")]
        public double DailyLossLimitDollars { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Spread Guard Enabled", Order = 4, GroupName = "2-Safety")]
        public bool SpreadGuardEnabled { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Max Spread (ticks)", Order = 5, GroupName = "2-Safety")]
        public int MaxSpreadTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Order Throttle (sec)", Order = 6, GroupName = "2-Safety")]
        public int OrderThrottleSeconds { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Telegram Token", Order = 1, GroupName = "3-Telegram")]
        public string TelegramToken { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Telegram Chat ID", Order = 2, GroupName = "3-Telegram")]
        public string TelegramChatId { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Confirm Timeout (sec)", Order = 3, GroupName = "3-Telegram")]
        public int ConfirmTimeoutSec { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Cancel on Timeout", Order = 4, GroupName = "3-Telegram")]
        public bool CancelOnTimeout { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Verbose Logs", Order = 1, GroupName = "4-Debug")]
        public bool VerboseLogs { get; set; }
        #endregion

        // =====================================================================
        // INITIALISATION
        // =====================================================================
        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "GoldOrderFlowStrategy v6";
                Description = "Stratégie Pullback Hunter - Mode Unmanaged";

                Mode = TradingMode.AssistantOnly;
                EntryOrder = EntryOrderType.LimitWithFallback;
                LimitOffsetTicks = 1;
                LimitFallbackSeconds = 8;
                MaxContracts = 2;
                MaxTradesPerDay = 3;

                HardBreachEnabled = true;
                HardBreachNLVThreshold = 147500; // Pour compte 150k
                DailyLossLimitDollars = 3000;

                SpreadGuardEnabled = true;
                MaxSpreadTicks = 2;
                OrderThrottleSeconds = 3;

                TelegramToken = "";
                TelegramChatId = "";
                ConfirmTimeoutSec = 45;
                CancelOnTimeout = true;
                VerboseLogs = false;

                // CRITIQUE: Mode Unmanaged pour la vitesse
                IsUnmanaged = true;
                BarsRequiredToTrade = 20;
                TraceOrders = true;
            }
            else if (State == State.Configure)
            {
                // CRITIQUE: OnEachTick pour le fallback 8 secondes
                Calculate = Calculate.OnEachTick;
            }
            else if (State == State.DataLoaded)
            {
                _sessionStartNLV = GetAccountNLV();
                _tickValue = GOFSignalBus.GetTickValue(); // Récupéré depuis l'indicator
                Print($"[STRAT] Démarré - Mode={Mode} - Unmanaged Mode ACTIF");
            }
        }

        // =====================================================================
        // BOUCLE PRINCIPALE
        // =====================================================================
        protected override void OnBarUpdate()
        {
            if (CurrentBar < BarsRequiredToTrade) return;
            if (_strategyKilled) return;

            // Reset journalier à 17h ET (géré par TZManager dans l'indicator)
            if (DateTime.UtcNow.Date != _sessionDate.Date && DateTime.UtcNow.Hour == 22) // 17h ET en UTC
            {
                _tradesToday = 0;
                _sessionDate = DateTime.UtcNow;
                _hardBreachTriggered = false;
                _strategyKilled = false;
                Print("[STRAT] Reset session journalier");
            }

            // Hard Breach Check (toutes les 5 secondes)
            if (HardBreachEnabled && (DateTime.UtcNow - _lastNLVCheck).TotalSeconds >= 5)
            {
                CheckHardBreach();
                _lastNLVCheck = DateTime.UtcNow;
            }

            // Consommer les signaux du bus
            if (GOFSignalBus.TryConsume(out var sig))
            {
                if (sig.Direction == "BUY" || sig.Direction == "SELL")
                {
                    ProcessSignal(sig);
                }
            }

            // Gestion des confirmations SemiAuto
            CheckConfirmations();

            // LIMIT FALLBACK: Timeout -> Market
            if (EntryOrder == EntryOrderType.LimitWithFallback && _orderPending && _pendingLimitOrder != null)
            {
                if ((DateTime.Now - _limitOrderSentAt).TotalSeconds >= LimitFallbackSeconds)
                {
                    Print($"[FALLBACK] Timeout {LimitFallbackSeconds}s -> Market");
                    if (_pendingLimitOrder != null)
                        CancelOrder(_pendingLimitOrder);
                    SubmitFallbackMarket();
                }
            }

            // FLASH FILTER: Pulling/Spoof détecté -> Breakeven immédiat
            if (_inPosition && !_beApplied)
            {
                bool pulling = _isLong ? GOFSignalBus.IsBidPulling() : GOFSignalBus.IsAskPulling();
                bool spoof = GOFSignalBus.IsLadderSpoof();

                if (pulling || spoof)
                {
                    double latentPnL = _isLong
                        ? (Close[0] - _entryPrice) / TickSize * _tickValue * _entryQty
                        : (_entryPrice - Close[0]) / TickSize * _tickValue * _entryQty;

                    if (latentPnL > 0) // Seulement si en profit
                    {
                        ApplyBreakeven();
                        string reason = pulling ? "Pulling" : "Spoof";
                        Print($"[FLASH] {reason} -> Breakeven @ {_entryPrice:F2}");
                        if (!string.IsNullOrEmpty(TelegramToken))
                            SendTelegramAsync($"⚡ FLASH BE - {reason}\nBE @ {_entryPrice:F2}");
                    }
                }
            }

            // Gestion position (SL/TP)
            if (_inPosition)
                CheckStopTarget();
        }

        // =====================================================================
        // PROCESS SIGNAL
        // =====================================================================
        private void ProcessSignal(GOFSignalBus.SignalPacket sig)
        {
            if (_strategyKilled)
            {
                Print("[STRAT] Stratégie désactivée (Hard Breach)");
                return;
            }

            // Mode AssistantOnly
            if (Mode == TradingMode.AssistantOnly)
            {
                Print($"[ASSISTANT] Signal {sig.Direction} Score={sig.Score:F1} ApexConst={sig.ApexConstrained}");
                return;
            }

            // Mode AlertOnly
            if (Mode == TradingMode.AlertOnly)
            {
                Print($"[ALERTE] Signal {sig.Direction} @ {sig.EntryPrice:F2}");
                SendTelegramAsync($"🔔 ALERTE: {sig.Direction} @ {sig.EntryPrice:F2} (Score={sig.Score:F1})");
                return;
            }

            // Filtres de sécurité
            if (!CheckSpread()) return;
            if (_orderPending) return;
            if ((DateTime.Now - _lastOrderTime).TotalSeconds < OrderThrottleSeconds) return;
            if (_tradesToday >= MaxTradesPerDay) return;
            if (Position.MarketPosition != MarketPosition.Flat) return;

            // Stocker les paramètres
            _isLong = sig.Direction == "BUY";
            _entryPrice = sig.EntryPrice;
            _currentSL = sig.SLPrice;
            _tpPrice = sig.TPPrice;
            
            // Conviction Engine: Qty vient du signal (calculé par M4)
            _entryQty = Math.Min(sig.Qty, MaxContracts);

            string apexInfo = sig.ApexConstrained ? " (APEX constrained)" : "";
            Print($"[SIGNAL] {sig.Direction} @ {sig.EntryPrice:F2} | SL={sig.SLPrice:F2} TP={sig.TPPrice:F2} " +
                  $"Score={sig.Score:F1} Qty={_entryQty}{apexInfo}");

            // Mode SemiAuto: demande confirmation
            if (Mode == TradingMode.SemiAuto)
            {
                _pendingEntrySig = sig;
                _pendingEntryQty = _entryQty;
                RequestConfirmEntry(sig);
                return;
            }

            // Mode FullAuto: soumission directe
            SubmitEntry(sig);
        }

        // =====================================================================
        // SOUMISSION ORDRES (UNMANAGED)
        // =====================================================================
        private void SubmitEntry(GOFSignalBus.SignalPacket sig)
        {
            _orderPending = true;
            _lastOrderTime = DateTime.Now;

            try
            {
                switch (EntryOrder)
                {
                    case EntryOrderType.Market:
                        _entryOrder = SubmitOrderUnmanaged(0, _isLong ? OrderAction.Buy : OrderAction.Sell,
                                                          OrderType.Market, _entryQty, 0, 0, "", "Entry");
                        Print($"[UNMANAGED] Market {(_isLong ? "BUY" : "SELL")} {_entryQty}ct");
                        break;

                    case EntryOrderType.Limit:
                    case EntryOrderType.LimitWithFallback:
                        double limitPx = _isLong
                            ? sig.EntryPrice - LimitOffsetTicks * TickSize
                            : sig.EntryPrice + LimitOffsetTicks * TickSize;

                        _entryOrder = SubmitOrderUnmanaged(0, _isLong ? OrderAction.Buy : OrderAction.Sell,
                                                          OrderType.Limit, _entryQty, limitPx, 0, "", "Entry");
                        _pendingLimitOrder = _entryOrder;
                        _limitOrderSentAt = DateTime.Now;
                        Print($"[UNMANAGED] Limit {(_isLong ? "BUY" : "SELL")} {_entryQty}ct @ {limitPx:F2}");
                        break;
                }

                // Placer SL et TP immédiatement après l'ordre d'entrée
                if (_entryOrder != null)
                {
                    PlaceStopLoss();
                    PlaceTakeProfit();
                }
            }
            catch (Exception ex)
            {
                Print($"[ERREUR] SubmitEntry: {ex.Message}");
                _orderPending = false;
            }
        }

        private void SubmitFallbackMarket()
        {
            try
            {
                _entryOrder = SubmitOrderUnmanaged(0, _isLong ? OrderAction.Buy : OrderAction.Sell,
                                                  OrderType.Market, _entryQty, 0, 0, "", "Entry");
                Print("[FALLBACK] Market soumis");
                _pendingLimitOrder = null;
            }
            catch (Exception ex)
            {
                Print($"[FALLBACK] Erreur: {ex.Message}");
                _orderPending = false;
            }
        }

        private void PlaceStopLoss()
        {
            try
            {
                double stopPrice = _isLong
                    ? _currentSL
                    : _currentSL;

                _stopOrder = SubmitOrderUnmanaged(0, _isLong ? OrderAction.Sell : OrderAction.Buy,
                                                  OrderType.StopMarket, _entryQty, 0, stopPrice, "", "StopLoss");
                Print($"[SL] Placé @ {stopPrice:F2}");
            }
            catch (Exception ex)
            {
                Print($"[ERREUR] PlaceSL: {ex.Message}");
            }
        }

        private void PlaceTakeProfit()
        {
            try
            {
                double targetPrice = _isLong
                    ? _tpPrice
                    : _tpPrice;

                _targetOrder = SubmitOrderUnmanaged(0, _isLong ? OrderAction.Sell : OrderAction.Buy,
                                                    OrderType.Limit, _entryQty, targetPrice, 0, "", "TakeProfit");
                Print($"[TP] Placé @ {targetPrice:F2}");
            }
            catch (Exception ex)
            {
                Print($"[ERREUR] PlaceTP: {ex.Message}");
            }
        }

        private void MoveSL(double newSL)
        {
            try
            {
                if (_stopOrder != null)
                    CancelOrder(_stopOrder);

                _stopOrder = SubmitOrderUnmanaged(0, _isLong ? OrderAction.Sell : OrderAction.Buy,
                                                  OrderType.StopMarket, _entryQty, 0, newSL, "", "StopLoss");
                Print($"[SL] Déplacé -> {newSL:F2}");
            }
            catch (Exception ex)
            {
                Print($"[ERREUR] MoveSL: {ex.Message}");
            }
        }

        private void ApplyBreakeven()
        {
            if (_beApplied) return;

            double bevenSL = _isLong
                ? _entryPrice + TickSize
                : _entryPrice - TickSize;

            MoveSL(bevenSL);
            _currentSL = bevenSL;
            _beApplied = true;

            Print($"[BE] Breakeven activé @ {_entryPrice:F2}");
        }

        // =====================================================================
        // SEMI-AUTO: CONFIRMATIONS
        // =====================================================================
        private void RequestConfirmEntry(GOFSignalBus.SignalPacket sig)
        {
            _confirmState = ConfirmState.WaitingEntryConfirm;
            _confirmSentAt = DateTime.Now;

            string msg =
                $"📗 {sig.Direction} — VALIDER L'ENTRÉE ?\n" +
                $"Entrée: {sig.EntryPrice:F2}\n" +
                $"Stop: {sig.SLPrice:F2}\n" +
                $"TP: {sig.TPPrice:F2}\n" +
                $"Score: {sig.Score:F1}\n" +
                $"Raison: {sig.Reason}\n" +
                $"Apex: {(sig.ApexConstrained ? "⚠️ RESTREINT" : "✅ NORMAL")}\n" +
                $"⏱ Timeout {ConfirmTimeoutSec}s";

            SendTelegramAsync(msg);
            Print($"[CONFIRM] Demande entrée - timeout {ConfirmTimeoutSec}s");
        }

        private void RequestConfirmTP1(double tp1Price, double pnlTicks)
        {
            _confirmState = ConfirmState.WaitingTP1Confirm;
            _confirmSentAt = DateTime.Now;

            string msg =
                $"⚡ TP1 ATTEINT — Validation requise\n" +
                $"TP1: {tp1Price:F2}\n" +
                $"PnL: +{pnlTicks:F1}t\n" +
                $"Scale-out: {_scaleOutPct:P0} à fermer\n" +
                $"✅ OUI → Breakeven + Trailing\n" +
                $"❌ NON → Fermer tout";

            SendTelegramAsync(msg);
        }

        private void RequestConfirmTrailing(double currentPrice)
        {
            _confirmState = ConfirmState.WaitingTrailingConfirm;
            _confirmSentAt = DateTime.Now;

            double pnl = _isLong
                ? (currentPrice - _entryPrice) / TickSize
                : (_entryPrice - currentPrice) / TickSize;

            string msg =
                $"🎯 TRAILING DISPONIBLE — Valider ?\n" +
                $"Prix: {currentPrice:F2}\n" +
                $"PnL: +{pnl:F1}t\n" +
                $"✅ OUI → Activer trailing\n" +
                $"❌ NON → Garder SL actuel";

            SendTelegramAsync(msg);
        }

        private void CheckConfirmations()
        {
            if (_confirmState == ConfirmState.Idle) return;

            if ((DateTime.Now - _confirmSentAt).TotalSeconds > ConfirmTimeoutSec)
            {
                if (_confirmState == ConfirmState.WaitingEntryConfirm)
                {
                    if (CancelOnTimeout)
                    {
                        _confirmState = ConfirmState.Idle;
                        _pendingEntrySig = default;
                        Print("[CONFIRM] Timeout - annulé");
                        SendTelegramAsync("⏱ Timeout - Entrée annulée");
                    }
                    else
                    {
                        _confirmState = ConfirmState.Idle;
                        _entryQty = _pendingEntryQty;
                        SubmitEntry(_pendingEntrySig);
                        Print("[CONFIRM] Timeout - entrée auto");
                        SendTelegramAsync("⏱ Timeout - Entrée automatique");
                    }
                }
                else if (_confirmState == ConfirmState.WaitingTP1Confirm)
                {
                    _confirmState = ConfirmState.Idle;
                    Print("[CONFIRM] Timeout TP1 - pas d'action");
                }
                else if (_confirmState == ConfirmState.WaitingTrailingConfirm)
                {
                    _confirmState = ConfirmState.Idle;
                    Print("[CONFIRM] Timeout trailing - conservé");
                }
            }
        }

        public void HandleConfirmYes()
        {
            if (_confirmState == ConfirmState.WaitingEntryConfirm)
            {
                _confirmState = ConfirmState.Idle;
                _entryQty = _pendingEntryQty;
                SubmitEntry(_pendingEntrySig);
                Print("[CONFIRM] ✅ OUI - entrée validée");
                SendTelegramAsync("✅ Entrée validée");
            }
            else if (_confirmState == ConfirmState.WaitingTP1Confirm)
            {
                _confirmState = ConfirmState.Idle;
                ApplyBreakeven();
                Print("[CONFIRM] ✅ OUI - TP1 validé, BE activé");
                SendTelegramAsync("✅ TP1 validé - Breakeven activé");

                if (_entryQty >= 2)
                {
                    double cur = _isLong ? GetCurrentAsk() : GetCurrentBid();
                    RequestConfirmTrailing(cur);
                }
            }
            else if (_confirmState == ConfirmState.WaitingTrailingConfirm)
            {
                _confirmState = ConfirmState.Idle;
                Print("[CONFIRM] ✅ OUI - trailing activé");
                SendTelegramAsync("✅ Trailing activé");
            }
        }

        public void HandleConfirmNo()
        {
            if (_confirmState == ConfirmState.WaitingEntryConfirm)
            {
                _confirmState = ConfirmState.Idle;
                Print("[CONFIRM] ❌ NON - entrée refusée");
                SendTelegramAsync("❌ Entrée refusée");
            }
            else if (_confirmState == ConfirmState.WaitingTP1Confirm)
            {
                _confirmState = ConfirmState.Idle;
                SafeFlattenAll("Refus TP1");
                Print("[CONFIRM] ❌ NON - position fermée");
                SendTelegramAsync("❌ TP1 refusé - position fermée");
            }
            else if (_confirmState == ConfirmState.WaitingTrailingConfirm)
            {
                _confirmState = ConfirmState.Idle;
                Print("[CONFIRM] ❌ NON - pas de trailing");
                SendTelegramAsync("❌ Trailing refusé");
            }
        }

        // =====================================================================
        // GESTION POSITION
        // =====================================================================
        private void CheckStopTarget()
        {
            double currentPrice = _isLong ? GetCurrentBid() : GetCurrentAsk();

            // Détection TP1 (approximatif car on n'a pas de fill explicite)
            if (!_tp1Hit && _inPosition)
            {
                double tp1Price = _isLong
                    ? _entryPrice + (_tpPrice - _entryPrice) * 0.5
                    : _entryPrice - (_entryPrice - _tpPrice) * 0.5;

                bool tp1Hit = _isLong
                    ? currentPrice >= tp1Price
                    : currentPrice <= tp1Price;

                if (tp1Hit)
                {
                    _tp1Hit = true;
                    double pnl = _isLong
                        ? (currentPrice - _entryPrice) / TickSize
                        : (_entryPrice - currentPrice) / TickSize;

                    Print($"[TP1] Atteint @ {currentPrice:F2} PnL={pnl:F1}t");

                    if (Mode == TradingMode.SemiAuto)
                    {
                        RequestConfirmTP1(currentPrice, pnl);
                    }
                    else
                    {
                        ApplyBreakeven();
                    }
                }
            }

            // Les SL/TP sont gérés par les ordres, pas besoin de vérifier ici
            // On les laisse faire leur travail
        }

        // =====================================================================
        // HARD BREACH PROTECTION
        // =====================================================================
        private void CheckHardBreach()
        {
            double nlv = GetAccountNLV();
            double dailyPnL = nlv - _sessionStartNLV;

            bool nlvBreach = nlv > 0 && nlv < HardBreachNLVThreshold;
            bool dailyBreach = DailyLossLimitDollars > 0 && dailyPnL < -Math.Abs(DailyLossLimitDollars);

            if (nlvBreach || dailyBreach)
            {
                string reason = nlvBreach
                    ? $"NLV {nlv:F0}$ < seuil {HardBreachNLVThreshold:F0}$"
                    : $"Perte jour {dailyPnL:F0}$ > limite {-DailyLossLimitDollars:F0}$";

                Print($"[HARD BREACH] ⛔ {reason}");
                SendTelegramAsync($"⛔ HARD BREACH: {reason}");

                TriggerHardBreach(reason);
            }
        }

        private void TriggerHardBreach(string reason)
        {
            if (_hardBreachTriggered) return;
            _hardBreachTriggered = true;
            _strategyKilled = true;

            SafeFlattenAll($"HARD BREACH: {reason}");
            GOFSignalBus.RequestFlatten($"HARD BREACH: {reason}");
        }

        // =====================================================================
        // FLATTEN D'URGENCE
        // =====================================================================
        private void SafeFlattenAll(string reason)
        {
            try
            {
                Print($"[FLATTEN] {reason}");

                // Annuler tous les ordres
                foreach (Order o in Orders)
                {
                    if (o.OrderState == OrderState.Working || o.OrderState == OrderState.Accepted)
                        CancelOrder(o);
                }

                // Fermer la position au market
                if (Position.MarketPosition == MarketPosition.Long)
                    SubmitOrderUnmanaged(0, OrderAction.Sell, OrderType.Market, Position.Quantity, 0, 0, "", "Flatten");
                else if (Position.MarketPosition == MarketPosition.Short)
                    SubmitOrderUnmanaged(0, OrderAction.Buy, OrderType.Market, Position.Quantity, 0, 0, "", "Flatten");

                ResetPosition();
            }
            catch (Exception ex)
            {
                Print($"[FLATTEN] Erreur: {ex.Message}");
            }
        }

        // =====================================================================
        // SPREAD GUARD
        // =====================================================================
        private bool CheckSpread()
        {
            if (!SpreadGuardEnabled) return true;

            try
            {
                double spread = (GetCurrentAsk() - GetCurrentBid()) / TickSize;
                if (spread > MaxSpreadTicks)
                {
                    if (VerboseLogs)
                        Print($"[SPREAD] Trop large: {spread:F1} > {MaxSpreadTicks}");
                    return false;
                }
                return true;
            }
            catch
            {
                return true;
            }
        }

        // =====================================================================
        // HELPERS
        // =====================================================================
        private double GetAccountNLV()
        {
            try
            {
                return Account.Get(AccountItem.NetLiquidation, Currency.UsDollar);
            }
            catch
            {
                return 0;
            }
        }

        private void ResetPosition()
        {
            _inPosition = false;
            _orderPending = false;
            _entryOrder = null;
            _stopOrder = null;
            _targetOrder = null;
            _pendingLimitOrder = null;
            _entryPrice = 0;
            _currentSL = 0;
            _tpPrice = 0;
            _tp1Hit = false;
            _beApplied = false;
        }

        // =====================================================================
        // TELEGRAM
        // =====================================================================
        private async Task SendTelegramAsync(string message)
        {
            if (string.IsNullOrWhiteSpace(TelegramToken) || TelegramToken == "VOTRE_TOKEN")
                return;

            try
            {
                string url = $"https://api.telegram.org/bot{TelegramToken}/sendMessage";
                string payload = $"{{\"chat_id\":\"{TelegramChatId}\",\"text\":\"{EscapeJson(message)}\",\"parse_mode\":\"Markdown\"}}";

                using var content = new StringContent(payload, Encoding.UTF8, "application/json");
                await _http.PostAsync(url, content);
            }
            catch (Exception ex)
            {
                if (VerboseLogs)
                    Print($"[TELEGRAM] Erreur: {ex.Message}");
            }
        }

        private string EscapeJson(string s)
        {
            return s.Replace("\\", "\\\\")
                    .Replace("\"", "\\\"")
                    .Replace("\n", "\\n")
                    .Replace("\r", "\\r");
        }

        // =====================================================================
        // EVENEMENTS NT8
        // =====================================================================
        protected override void OnExecutionUpdate(Execution execution, string executionId,
            double price, int quantity, MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution.Order == null) return;

            // Fill de l'entrée
            if (execution.Order.Name == "Entry" && execution.Order.OrderState == OrderState.Filled)
            {
                _orderPending = false;
                _inPosition = true;
                _entryPrice = price;
                _pendingLimitOrder = null;

                Print($"[FILL] Entry {quantity}ct @ {price:F2}");
            }

            // Fill du StopLoss
            if (execution.Order.Name == "StopLoss" && execution.Order.OrderState == OrderState.Filled)
            {
                double pnl = _isLong
                    ? (price - _entryPrice) / TickSize * _tickValue * _entryQty
                    : (_entryPrice - price) / TickSize * _tickValue * _entryQty;

                Print($"[FILL] StopLoss @ {price:F2} PnL={pnl:F0}$");
                _tradesToday++;
                ResetPosition();
            }

            // Fill du TakeProfit
            if (execution.Order.Name == "TakeProfit" && execution.Order.OrderState == OrderState.Filled)
            {
                double pnl = _isLong
                    ? (price - _entryPrice) / TickSize * _tickValue * _entryQty
                    : (_entryPrice - price) / TickSize * _tickValue * _entryQty;

                Print($"[FILL] TakeProfit @ {price:F2} PnL={pnl:F0}$");
                _tradesToday++;
                ResetPosition();
            }

            // Libérer le verrou si ordre annulé/rejeté
            if (execution.Order.Name == "Entry" &&
                (execution.Order.OrderState == OrderState.Cancelled ||
                 execution.Order.OrderState == OrderState.Rejected))
            {
                _orderPending = false;
                _pendingLimitOrder = null;
                Print($"[ORDRE] Entry {execution.Order.OrderState}");
            }
        }

        protected override void OnPositionUpdate(Position position, double averagePrice,
            int quantity, MarketPosition marketPosition)
        {
            if (marketPosition == MarketPosition.Flat && _inPosition)
            {
                _inPosition = false;
                Print("[POSITION] Fermée (détection externe)");
            }
        }
    }
}