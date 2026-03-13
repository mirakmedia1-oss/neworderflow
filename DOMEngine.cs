// DOMEngine.cs
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace NinjaTrader.NinjaScript.Indicators
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct DOMLevel
    {
        public double Price;
        public int Volume;
        public bool Active;
        private byte _p0;
        private short _p1;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Set(double p, int v) { Price = p; Volume = v; Active = true; }
        
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Clear() { Price = 0; Volume = 0; Active = false; }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct DOMSnapshot
    {
        // Profondeur globale
        public long TotalBidDepth;
        public long TotalAskDepth;
        public float RatioGlobal;
        public bool ImbalGlobal2x;
        public bool ImbalGlobal3x;

        // Top-10 passif
        public double PassiveBidAvg;
        public double PassiveAskAvg;
        public float RatioTop10;
        public bool ImbalTop10;

        // Top-3 pour vélocité
        public long Top3BidVol;
        public long Top3AskVol;
        public float Top3Ratio;
        public bool Top3BullPressure;
        public bool Top3BearPressure;
        public bool Top3Surge;

        // Murs
        public double BidWallPrice;
        public int BidWallVol;
        public double AskWallPrice;
        public int AskWallVol;
        public bool BidWallActive;
        public bool AskWallActive;

        // Vélocité des murs
        public float BidWallVelocity;
        public float AskWallVelocity;
        public bool BidWallAbsorbed;
        public bool AskWallAbsorbed;
        public bool BidWallSpoofed;
        public bool AskWallSpoofed;

        // Validation
        public int BidCount;
        public int AskCount;
        public bool IsDataValid;

        // Iceberg / Spoof
        public bool IcebergBuy;
        public bool IcebergSell;
        public bool SpoofBuy;
        public bool SpoofSell;
        public bool LadderSpoofBuy;
        public bool LadderSpoofSell;

        // Stacked DOM
        public int StackedBullCount;
        public int StackedBearCount;
        public bool StackedBullDOM;
        public bool StackedBearDOM;

        // Diagonal
        public bool DiagonalBull;
        public bool DiagonalBear;
        public byte DiagonalCount;
        public float DiagonalBullScore;
        public float DiagonalBearScore;
        public bool DiagonalBullStrong;
        public bool DiagonalBearStrong;

        // Absorption
        public bool AbsorptionBullDOM;
        public bool AbsorptionBearDOM;

        // Trapped
        public bool TrappedBullDOM;
        public bool TrappedBearDOM;

        // Timestamp
        public long TimestampTicks;
        public int SnapshotBar;
    }

    public sealed class DOMEngine
    {
        private const int MAX_LVL = 128;
        private const int MIN_VLD = 5;
        private const int MAX_ICE = 32;
        private const int MAX_SP = 32;
        private const int MAX_SNAP = 128;
        private const long ICE_MS = 10_000L;
        private const long SP_MS = 5_000L;
        private const long SNAP_MS = 500L;

        private readonly DOMLevel[] _bids = new DOMLevel[MAX_LVL];
        private readonly DOMLevel[] _asks = new DOMLevel[MAX_LVL];
        private int _bCnt, _aCnt;

        // Iceberg tracking
        private readonly double[] _iP = new double[MAX_ICE];
        private readonly int[] _iR = new int[MAX_ICE];
        private readonly long[] _iT = new long[MAX_ICE];
        private readonly bool[] _iBd = new bool[MAX_ICE];
        private int _iH, _iN;

        // Spoof tracking
        private readonly double[] _sP = new double[MAX_SP];
        private readonly long[] _sOri = new long[MAX_SP];
        private readonly long[] _sCur = new long[MAX_SP];
        private readonly long[] _sT = new long[MAX_SP];
        private readonly bool[] _sBd = new bool[MAX_SP];
        private int _sH, _sN;

        // Snapshot précédent pour spoof
        private readonly double[] _prevP = new double[MAX_SNAP];
        private readonly long[] _prevV = new long[MAX_SNAP];
        private int _prevN;
        private long _lastSnapMs;

        // Données précédentes pour vélocité
        private double _prevBidWallVol, _prevAskWallVol;
        private double _prevBidWallPrice, _prevAskWallPrice;
        private long _prevBidWallMs, _prevAskWallMs;
        private float _prevTop3Ratio;

        // Double buffer
        private readonly object _lock = new object();
        private DOMSnapshot _snapA, _snapB;
        private volatile int _act;

        public ref DOMSnapshot Snap => ref (_act == 0 ? ref _snapA : ref _snapB);

        // Paramètres
        public double TickSize = 0.1;
        public int WallThresh = 200;
        public double WallDistTk = 10.0;
        public double IceTolTk = 3.0;
        public int IceMinR = 3;
        public float Imb2x = 2.0f;
        public float Imb3x = 3.0f;
        public float Imb10 = 2.0f;
        public double SpDistTk = 10.0;
        public double SpTol = 1.2;
        public int LadN = 3;
        public int StkMin = 3;
        public float StkRatio = 3.0f;
        public int DiagMin = 3;
        public float AbsDeltaMaxPct = 0.15f;
        public Action<string> WarnLog;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void OnMarketDepth(double price, int vol, bool isBid)
        {
            lock (_lock)
            {
                if (isBid)
                    UpdateSide(_bids, ref _bCnt, price, vol);
                else
                    UpdateSide(_asks, ref _aCnt, price, vol);

                if (vol >= WallThresh)
                    TrackIceberg(price, vol, isBid);
                
                if (vol >= (int)(WallThresh * SpTol))
                    TrackSpoof(price, vol, isBid);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void UpdateSide(DOMLevel[] arr, ref int cnt, double p, int v)
        {
            for (int i = 0; i < cnt; i++)
            {
                if (Math.Abs(arr[i].Price - p) < 1e-9)
                {
                    if (v > 0)
                        arr[i].Volume = v;
                    else
                    {
                        arr[i] = arr[cnt - 1];
                        arr[cnt - 1].Clear();
                        cnt--;
                    }
                    return;
                }
            }
            
            if (v > 0 && cnt < MAX_LVL)
            {
                arr[cnt].Set(p, v);
                cnt++;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void TrackIceberg(double p, int v, bool bid)
        {
            long t = DateTime.UtcNow.Ticks;
            double tol = IceTolTk * TickSize;

            for (int i = 0; i < _iN; i++)
            {
                int x = (_iH + i) % MAX_ICE;
                if (_iBd[x] != bid || Math.Abs(_iP[x] - p) > tol) continue;
                if ((t - _iT[x]) / TimeSpan.TicksPerMillisecond > ICE_MS) continue;
                _iR[x]++;
                return;
            }

            int w = (_iH + _iN) % MAX_ICE;
            if (_iN == MAX_ICE)
                _iH = (_iH + 1) % MAX_ICE;
            else
                _iN++;

            _iP[w] = p;
            _iR[w] = 1;
            _iT[w] = t;
            _iBd[w] = bid;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void TrackSpoof(double p, int v, bool bid)
        {
            for (int i = 0; i < _sN; i++)
            {
                int x = (_sH + i) % MAX_SP;
                if (_sBd[x] != bid || Math.Abs(_sP[x] - p) > 1e-9) continue;
                _sCur[x] = v;
                return;
            }

            int w = (_sH + _sN) % MAX_SP;
            if (_sN == MAX_SP)
                _sH = (_sH + 1) % MAX_SP;
            else
                _sN++;

            _sP[w] = p;
            _sOri[w] = v;
            _sCur[w] = v;
            _sT[w] = DateTime.UtcNow.Ticks;
            _sBd[w] = bid;
        }

        public void ComputeSnapshot(double curPrice, int curBar,
                                     double closedDelta, double closedVol,
                                     double volMean, double volStdDev,
                                     double prevHigh, double prevLow)
        {
            ref DOMSnapshot dst = ref (_act == 0 ? ref _snapB : ref _snapA);

            int bC, aC;
            lock (_lock) { bC = _bCnt; aC = _aCnt; }

            dst.BidCount = bC;
            dst.AskCount = aC;
            dst.IsDataValid = bC >= MIN_VLD && aC >= MIN_VLD;

            if (!dst.IsDataValid)
            {
                WarnLog?.Invoke($"[DOM] Bid={bC} Ask={aC} < {MIN_VLD}");
                dst.TimestampTicks = DateTime.UtcNow.Ticks;
                dst.SnapshotBar = curBar;
                _act = _act == 0 ? 1 : 0;
                return;
            }

            // Profondeur totale
            long totB = 0, totA = 0;
            for (int i = 0; i < bC; i++) totB += _bids[i].Volume;
            for (int i = 0; i < aC; i++) totA += _asks[i].Volume;
            dst.TotalBidDepth = totB;
            dst.TotalAskDepth = totA;

            float rG = totA > 0 ? (float)totB / totA : 9999f;
            dst.RatioGlobal = rG;
            dst.ImbalGlobal2x = rG >= Imb2x || rG <= 1f / Imb2x;
            dst.ImbalGlobal3x = rG >= Imb3x || rG <= 1f / Imb3x;

            // Top-10 passif
            double rng10 = WallDistTk * 20.0 * TickSize;
            long sB10 = 0, sA10 = 0;
            int cB10 = 0, cA10 = 0;

            for (int i = 0; i < bC && cB10 < 10; i++)
            {
                double d = curPrice - _bids[i].Price;
                if (d >= 0 && d <= rng10) { sB10 += _bids[i].Volume; cB10++; }
            }
            for (int i = 0; i < aC && cA10 < 10; i++)
            {
                double d = _asks[i].Price - curPrice;
                if (d >= 0 && d <= rng10) { sA10 += _asks[i].Volume; cA10++; }
            }

            dst.PassiveBidAvg = cB10 > 0 ? (double)sB10 / cB10 : 0;
            dst.PassiveAskAvg = cA10 > 0 ? (double)sA10 / cA10 : 0;
            float r10 = dst.PassiveAskAvg > 0 ? (float)(dst.PassiveBidAvg / dst.PassiveAskAvg) : (dst.PassiveBidAvg > 0 ? 9999f : 1f);
            dst.RatioTop10 = r10;
            dst.ImbalTop10 = r10 >= Imb10 || r10 <= 1f / Imb10;

            // Top-3 pour vélocité et surge
            long top3Bid = 0, top3Ask = 0;
            int top3BidCnt = 0, top3AskCnt = 0;

            for (int i = 0; i < bC && top3BidCnt < 3; i++)
            {
                top3Bid += _bids[i].Volume;
                top3BidCnt++;
            }
            for (int i = 0; i < aC && top3AskCnt < 3; i++)
            {
                top3Ask += _asks[i].Volume;
                top3AskCnt++;
            }

            dst.Top3BidVol = top3Bid;
            dst.Top3AskVol = top3Ask;
            dst.Top3Ratio = top3Ask > 0 ? (float)top3Bid / top3Ask : (top3Bid > 0 ? 9999f : 1f);
            dst.Top3BullPressure = dst.Top3Ratio > 1.5f;
            dst.Top3BearPressure = dst.Top3Ratio < 0.67f;
            
            // Détection surge (changement brutal du ratio Top-3)
            float ratioChange = Math.Abs(dst.Top3Ratio - _prevTop3Ratio);
            dst.Top3Surge = ratioChange > 0.8f;
            _prevTop3Ratio = dst.Top3Ratio;

            // Murs
            double wd = WallDistTk * TickSize;
            int bWV = 0, aWV = 0;
            double bWP = 0, aWP = 0;

            for (int i = 0; i < bC; i++)
            {
                double d = curPrice - _bids[i].Price;
                if (d >= 0 && d <= wd && _bids[i].Volume > bWV)
                {
                    bWV = _bids[i].Volume;
                    bWP = _bids[i].Price;
                }
            }
            for (int i = 0; i < aC; i++)
            {
                double d = _asks[i].Price - curPrice;
                if (d >= 0 && d <= wd && _asks[i].Volume > aWV)
                {
                    aWV = _asks[i].Volume;
                    aWP = _asks[i].Price;
                }
            }

            dst.BidWallPrice = bWP;
            dst.BidWallVol = bWV;
            dst.BidWallActive = bWV >= WallThresh;
            dst.AskWallPrice = aWP;
            dst.AskWallVol = aWV;
            dst.AskWallActive = aWV >= WallThresh;

            // Vélocité des murs
            long nowMs = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;

            if (dst.BidWallActive && _prevBidWallVol > 0 &&
                Math.Abs(dst.BidWallPrice - _prevBidWallPrice) < TickSize * 2)
            {
                long dtMs = Math.Max(1, nowMs - _prevBidWallMs);
                double consumed = Math.Max(0, _prevBidWallVol - dst.BidWallVol);
                dst.BidWallVelocity = (float)(consumed / dtMs * 1000.0);
                dst.BidWallAbsorbed = dtMs > 300 && consumed > _prevBidWallVol * 0.20;
                dst.BidWallSpoofed = dtMs < 100 && consumed > _prevBidWallVol * 0.30;
            }

            if (dst.BidWallActive)
            {
                _prevBidWallVol = dst.BidWallVol;
                _prevBidWallMs = nowMs;
                _prevBidWallPrice = dst.BidWallPrice;
            }

            if (dst.AskWallActive && _prevAskWallVol > 0 &&
                Math.Abs(dst.AskWallPrice - _prevAskWallPrice) < TickSize * 2)
            {
                long dtMs = Math.Max(1, nowMs - _prevAskWallMs);
                double consumed = Math.Max(0, _prevAskWallVol - dst.AskWallVol);
                dst.AskWallVelocity = (float)(consumed / dtMs * 1000.0);
                dst.AskWallAbsorbed = dtMs > 300 && consumed > _prevAskWallVol * 0.20;
                dst.AskWallSpoofed = dtMs < 100 && consumed > _prevAskWallVol * 0.30;
            }

            if (dst.AskWallActive)
            {
                _prevAskWallVol = dst.AskWallVol;
                _prevAskWallMs = nowMs;
                _prevAskWallPrice = dst.AskWallPrice;
            }

            // Stacked DOM
            CalcStacked(ref dst, _bids, bC, _asks, aC, curPrice);

            // Diagonal
            CalcDiagonal(ref dst, _bids, bC, _asks, aC, curPrice);

            // Iceberg
            long nowT = DateTime.UtcNow.Ticks;
            CalcIceberg(ref dst, nowT);

            // Spoof
            CalcSpoof(ref dst, curPrice, nowT, bC, aC);

            dst.TimestampTicks = nowT;
            dst.SnapshotBar = curBar;

            _act = _act == 0 ? 1 : 0;
        }

        private void CalcStacked(ref DOMSnapshot d,
                                  DOMLevel[] B, int bC, DOMLevel[] A, int aC, double px)
        {
            double rng = WallDistTk * 30.0 * TickSize;
            double tol = TickSize * 1.5;
            int sB = 0, sA = 0, mB = 0, mA = 0;

            for (int i = 0; i < bC; i++)
            {
                if (Math.Abs(B[i].Price - px) > rng) { sB = 0; continue; }
                
                int aVol = 0;
                for (int j = 0; j < aC; j++)
                {
                    if (Math.Abs(A[j].Price - B[i].Price) <= tol)
                    {
                        aVol = A[j].Volume;
                        break;
                    }
                }
                
                if (aVol > 0 && (float)B[i].Volume / aVol >= StkRatio)
                    sB++;
                else
                    sB = 0;
                    
                mB = Math.Max(mB, sB);
            }

            for (int i = 0; i < aC; i++)
            {
                if (Math.Abs(A[i].Price - px) > rng) { sA = 0; continue; }
                
                int bVol = 0;
                for (int j = 0; j < bC; j++)
                {
                    if (Math.Abs(B[j].Price - A[i].Price) <= tol)
                    {
                        bVol = B[j].Volume;
                        break;
                    }
                }
                
                if (bVol > 0 && (float)A[i].Volume / bVol >= StkRatio)
                    sA++;
                else
                    sA = 0;
                    
                mA = Math.Max(mA, sA);
            }

            d.StackedBullCount = mB;
            d.StackedBearCount = mA;
            d.StackedBullDOM = mB >= StkMin;
            d.StackedBearDOM = mA >= StkMin;
        }

        private void CalcDiagonal(ref DOMSnapshot d,
                                   DOMLevel[] B, int bC, DOMLevel[] A, int aC, double px)
        {
            double rng = WallDistTk * 20.0 * TickSize;
            double tol = TickSize * 1.5;
            int dB = 0, dA = 0;
            double sumRatioBull = 0, sumRatioBear = 0;

            for (int i = 0; i < bC - 1; i++)
            {
                if (Math.Abs(B[i].Price - px) > rng) continue;
                
                double nextP = B[i].Price - TickSize;
                for (int j = 0; j < aC; j++)
                {
                    if (Math.Abs(A[j].Price - nextP) > tol) continue;
                    
                    double ratio = A[j].Volume > 0 ? (double)B[i].Volume / A[j].Volume : 0;
                    if (ratio >= StkRatio)
                    {
                        dB++;
                        sumRatioBull += ratio;
                    }
                    break;
                }
            }

            for (int i = 0; i < aC - 1; i++)
            {
                if (Math.Abs(A[i].Price - px) > rng) continue;
                
                double nextP = A[i].Price + TickSize;
                for (int j = 0; j < bC; j++)
                {
                    if (Math.Abs(B[j].Price - nextP) > tol) continue;
                    
                    double ratio = B[j].Volume > 0 ? (double)A[i].Volume / B[j].Volume : 0;
                    if (ratio >= StkRatio)
                    {
                        dA++;
                        sumRatioBear += ratio;
                    }
                    break;
                }
            }

            d.DiagonalBull = dB >= DiagMin;
            d.DiagonalBear = dA >= DiagMin;
            d.DiagonalCount = (byte)Math.Min(dB + dA, 255);
            d.DiagonalBullScore = dB > 0 ? (float)(sumRatioBull / dB) : 0f;
            d.DiagonalBearScore = dA > 0 ? (float)(sumRatioBear / dA) : 0f;
            d.DiagonalBullStrong = d.DiagonalBullScore >= 4.0f;
            d.DiagonalBearStrong = d.DiagonalBearScore >= 4.0f;
        }

        private void CalcIceberg(ref DOMSnapshot d, long nowT)
        {
            d.IcebergBuy = d.IcebergSell = false;
            
            for (int i = 0; i < _iN; i++)
            {
                int x = (_iH + i) % MAX_ICE;
                if ((nowT - _iT[x]) / TimeSpan.TicksPerMillisecond > ICE_MS) continue;
                if (_iR[x] < IceMinR) continue;
                
                if (_iBd[x])
                    d.IcebergBuy = true;
                else
                    d.IcebergSell = true;
            }
        }

        private void CalcSpoof(ref DOMSnapshot d, double px, long nowT, int bC, int aC)
        {
            d.SpoofBuy = d.SpoofSell = d.LadderSpoofBuy = d.LadderSpoofSell = false;
            
            double spDist = SpDistTk * TickSize;
            long nowMs = nowT / TimeSpan.TicksPerMillisecond;
            int bdis = 0, adis = 0;

            // Comparaison avec snapshot précédent
            if ((nowMs - _lastSnapMs) >= SNAP_MS)
            {
                double[] cP = new double[MAX_SNAP];
                long[] cV = new long[MAX_SNAP];
                int cN = 0;

                lock (_lock)
                {
                    for (int i = 0; i < bC && cN < MAX_SNAP; i++)
                    {
                        cP[cN] = _bids[i].Price;
                        cV[cN] = _bids[i].Volume;
                        cN++;
                    }
                    for (int i = 0; i < aC && cN < MAX_SNAP; i++)
                    {
                        cP[cN] = _asks[i].Price;
                        cV[cN] = -_asks[i].Volume;
                        cN++;
                    }
                }

                // Comparer avec snapshot précédent
                for (int p = 0; p < _prevN; p++)
                {
                    if (Math.Abs(_prevV[p]) < WallThresh * SpTol || Math.Abs(px - _prevP[p]) > spDist)
                        continue;
                        
                    bool found = false;
                    for (int c = 0; c < cN; c++)
                    {
                        if (Math.Abs(cP[c] - _prevP[p]) < 1e-9)
                        {
                            found = true;
                            break;
                        }
                    }
                    
                    if (!found)
                    {
                        if (_prevV[p] > 0)
                            bdis++;
                        else
                            adis++;
                    }
                }

                // Mettre à jour snapshot
                _prevN = 0;
                for (int c = 0; c < cN && _prevN < MAX_SNAP; c++)
                {
                    _prevP[_prevN] = cP[c];
                    _prevV[_prevN] = cV[c];
                    _prevN++;
                }
                _lastSnapMs = nowMs;
            }

            if (bdis > 0) d.SpoofSell = true;
            if (adis > 0) d.SpoofBuy = true;
            if (bdis >= LadN) { d.LadderSpoofSell = true; d.SpoofSell = true; }
            if (adis >= LadN) { d.LadderSpoofBuy = true; d.SpoofBuy = true; }

            // Vérifier les spoofs en cours
            for (int i = 0; i < _sN; i++)
            {
                int x = (_sH + i) % MAX_SP;
                long ms = (nowT - _sT[x]) / TimeSpan.TicksPerMillisecond;
                if (ms > SP_MS * 3 || Math.Abs(px - _sP[x]) > spDist) continue;
                
                double pct = _sOri[x] > 0 ? (double)_sCur[x] / _sOri[x] : 1.0;
                if (pct < 0.25)
                {
                    if (_sBd[x])
                        d.SpoofSell = true;
                    else
                        d.SpoofBuy = true;
                }
            }
        }

        public void ResetBuffers()
        {
            lock (_lock)
            {
                _iH = _iN = 0;
                _sH = _sN = 0;
                _prevN = 0;
                _lastSnapMs = 0;
                _prevBidWallVol = _prevAskWallVol = 0;
                _prevBidWallMs = _prevAskWallMs = 0;
                _prevTop3Ratio = 1.0f;
            }
        }
    }
}