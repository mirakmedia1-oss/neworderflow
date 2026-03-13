// M1_MacroService.cs
using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;

namespace NinjaTrader.NinjaScript.Indicators
{
    public struct MacroSnapshot
    {
        public double DXY_Price;
        public double DXY_ZScore;
        public double Silver_Price;
        public double Silver_ZScore;
        public double US10Y_Yield;
        public double US10Y_ZScore;
        public double SPX_Price;
        public double SPX_ZScore;
        public bool IsValid;
        public string LastError;
        public DateTime Timestamp;
    }

    public sealed class MacroService
    {
        private readonly string _symbol;
        private readonly Action<string> _log;
        private readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };

        private readonly string _cacheDir;
        private readonly TimeSpan _cacheDuration = TimeSpan.FromMinutes(15);

        private MacroSnapshot _snap;
        private DateTime _lastFetch = DateTime.MinValue;

        private RollingStats _dxyStats = new RollingStats(50);
        private RollingStats _silverStats = new RollingStats(50);
        private RollingStats _us10yStats = new RollingStats(50);
        private RollingStats _spxStats = new RollingStats(50);

        private const string FINNHUB_KEY = "d6muai9r01qir35ih260d6muai9r01qir35ih26g";

        public MacroService(string symbol, Action<string> log)
        {
            _symbol = symbol;
            _log = log;

            _cacheDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GoldOrderFlow", "MacroCache");
            Directory.CreateDirectory(_cacheDir);
        }

        public async Task RefreshAsync()
        {
            if ((DateTime.UtcNow - _lastFetch).TotalMinutes < 5)
                return;

            _lastFetch = DateTime.UtcNow;

            try
            {
                var dxyTask = FetchWithCacheAsync("DXY", FetchDXYAsync);
                var silverTask = FetchWithCacheAsync("SILVER", FetchSilverAsync);
                var us10yTask = FetchWithCacheAsync("US10Y", FetchUS10YAsync);
                var spxTask = FetchWithCacheAsync("SPX", FetchSPXAsync);

                await Task.WhenAll(dxyTask, silverTask, us10yTask, spxTask);

                _snap.DXY_Price = dxyTask.Result;
                _snap.Silver_Price = silverTask.Result;
                _snap.US10Y_Yield = us10yTask.Result;
                _snap.SPX_Price = spxTask.Result;

                _snap.DXY_ZScore = _dxyStats.Push(_snap.DXY_Price);
                _snap.Silver_ZScore = _silverStats.Push(_snap.Silver_Price);
                _snap.US10Y_ZScore = _us10yStats.Push(_snap.US10Y_Yield);
                _snap.SPX_ZScore = _spxStats.Push(_snap.SPX_Price);

                _snap.IsValid = true;
                _snap.LastError = "";
                _snap.Timestamp = DateTime.UtcNow;

                _log($"[MACRO] DXY={_snap.DXY_Price:F2} Silver={_snap.Silver_Price:F2} US10Y={_snap.US10Y_Yield:F2}% SPX={_snap.SPX_Price:F0}");
            }
            catch (Exception ex)
            {
                _snap.IsValid = false;
                _snap.LastError = ex.Message;
                _snap.Timestamp = DateTime.UtcNow;
                _log($"[MACRO] Erreur: {ex.Message}");
            }
        }

        private async Task<double> FetchWithCacheAsync(string key, Func<Task<double>> fetchFunc)
        {
            string cacheFile = Path.Combine(_cacheDir, $"{key}.cache");

            if (File.Exists(cacheFile))
            {
                try
                {
                    string content = File.ReadAllText(cacheFile);
                    var parts = content.Split('|');
                    if (parts.Length == 2)
                    {
                        double cachedValue = double.Parse(parts[0]);
                        DateTime cachedTime = DateTime.Parse(parts[1]);
                        if ((DateTime.UtcNow - cachedTime) < _cacheDuration)
                            return cachedValue;
                    }
                }
                catch { }
            }

            double value = await fetchFunc();

            try
            {
                File.WriteAllText(cacheFile, $"{value}|{DateTime.UtcNow}");
            }
            catch { }

            return value;
        }

        private async Task<double> FetchDXYAsync()
        {
            string url = $"https://finnhub.io/api/v1/quote?symbol=DX-Y.NYB&token={FINNHUB_KEY}";
            string json = await _http.GetStringAsync(url);
            return ParseJsonDouble(json, "c");
        }

        private async Task<double> FetchSilverAsync()
        {
            string url = $"https://finnhub.io/api/v1/quote?symbol=SI&token={FINNHUB_KEY}";
            string json = await _http.GetStringAsync(url);
            return ParseJsonDouble(json, "c");
        }

        private async Task<double> FetchUS10YAsync()
        {
            string url = $"https://finnhub.io/api/v1/treasury?symbol=US10Y&token={FINNHUB_KEY}";
            string json = await _http.GetStringAsync(url);
            return ParseJsonDouble(json, "yield");
        }

        private async Task<double> FetchSPXAsync()
        {
            string url = $"https://finnhub.io/api/v1/quote?symbol=SPX&token={FINNHUB_KEY}";
            string json = await _http.GetStringAsync(url);
            return ParseJsonDouble(json, "c");
        }

        private double ParseJsonDouble(string json, string field)
        {
            string key = $"\"{field}\":";
            int idx = json.IndexOf(key);
            if (idx < 0) return 0;

            idx += key.Length;
            while (idx < json.Length && (json[idx] == ' ' || json[idx] == '"')) idx++;
            
            int end = json.IndexOfAny(new[] { ',', '}' }, idx);
            if (end < 0) end = json.Length;

            string valStr = json.Substring(idx, end - idx).Trim().Trim('"');
            
            return double.TryParse(valStr, System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out double result) ? result : 0;
        }

        public ref MacroSnapshot GetSnapshot() => ref _snap;
        
        public void Reset()
        {
            _dxyStats.Reset();
            _silverStats.Reset();
            _us10yStats.Reset();
            _spxStats.Reset();
            _snap = default;
        }
    }
}