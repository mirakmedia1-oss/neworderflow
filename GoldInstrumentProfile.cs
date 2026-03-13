// GoldInstrumentProfile.cs
using System;

namespace NinjaTrader.NinjaScript.Indicators
{
    public static class GoldInstrumentProfile
    {
        public enum GoldType { GC, MGC, NQ, MNQ, Unknown }
        public enum AssetFamily { Gold, Nasdaq, Unknown }

        public static GoldType Detect(string symbol)
        {
            if (string.IsNullOrEmpty(symbol)) return GoldType.Unknown;
            symbol = symbol.ToUpperInvariant();
            
            if (symbol.StartsWith("MNQ")) return GoldType.MNQ;
            if (symbol.StartsWith("NQ")) return GoldType.NQ;
            if (symbol.StartsWith("MGC")) return GoldType.MGC;
            if (symbol.StartsWith("GC")) return GoldType.GC;
            if (symbol.Contains("XAU")) return GoldType.GC;
            if (symbol.Contains("GOLD")) return GoldType.GC;
            
            return GoldType.Unknown;
        }

        public static AssetFamily GetFamily(GoldType type)
        {
            switch (type)
            {
                case GoldType.GC:
                case GoldType.MGC:
                    return AssetFamily.Gold;
                case GoldType.NQ:
                case GoldType.MNQ:
                    return AssetFamily.Nasdaq;
                default:
                    return AssetFamily.Unknown;
            }
        }

        public static double GetTickSize(GoldType type)
        {
            switch (type)
            {
                case GoldType.GC:
                case GoldType.MGC:
                    return 0.10;
                case GoldType.NQ:
                case GoldType.MNQ:
                    return 0.25;
                default:
                    return 0.10;
            }
        }

        public static double GetTickValue(GoldType type)
        {
            switch (type)
            {
                case GoldType.GC:
                    return 10.0;
                case GoldType.MGC:
                    return 1.0;
                case GoldType.NQ:
                    return 5.0;
                case GoldType.MNQ:
                    return 0.50;
                default:
                    return 10.0;
            }
        }

        public static int GetWallThresh(GoldType type)
        {
            switch (type)
            {
                case GoldType.GC:
                    return 200;
                case GoldType.MGC:
                    return 50;
                case GoldType.NQ:
                    return 500;
                case GoldType.MNQ:
                    return 50;
                default:
                    return 150;
            }
        }

        public static double GetAbsThreshMult(GoldType type)
        {
            switch (type)
            {
                case GoldType.GC:
                case GoldType.MGC:
                    return 0.75;
                case GoldType.NQ:
                case GoldType.MNQ:
                    return 1.10;
                default:
                    return 0.85;
            }
        }

        public static string GetDescription(GoldType type)
        {
            switch (type)
            {
                case GoldType.GC:
                    return "Gold 100oz";
                case GoldType.MGC:
                    return "Micro Gold 10oz";
                case GoldType.NQ:
                    return "E-mini Nasdaq";
                case GoldType.MNQ:
                    return "Micro Nasdaq";
                default:
                    return "Unknown";
            }
        }
    }
}