using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MotorWorkbench
{
    internal sealed class ModernDeviceSettings
    {
        // The activity lease serializes reads and writes for the connection.
        long readConnection;

        static bool Matches(Dictionary<string, object> req, string name, long expected)
        {
            object value;
            long parsed;
            return req.TryGetValue(name, out value) &&
                long.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.None,
                    CultureInfo.InvariantCulture, out parsed) && parsed == expected;
        }

        public object Read(H723Connection b, long connectionId)
        {
            var settings = b.ReadParams();
            readConnection = connectionId;
            return Envelope(settings, connectionId);
        }

        static object Envelope(BoardV2Params settings, long connectionId)
        {
            return new { ok = true, bootId = settings.BootId, connectionId, @params = SerializeParams(settings) };
        }

        public object Write(H723Connection b, long connectionId, Dictionary<string, object> req)
        {
            if (readConnection != connectionId)
                throw new InvalidOperationException("写入参数前请读取当前板卡的参数。");
            if (!Matches(req, "bootId", b.Features.BootId) || !Matches(req, "connectionId", connectionId))
                throw new InvalidOperationException("板卡连接已变化，请重新读取参数后再写入。");
            bool persist = ModernRequest.Bool(req, "persist", true);
            var p = b.ReadParams().Clone();
            if (req.ContainsKey("dynDecimals")) p.DynDecimals = (byte)Math.Max(0, Math.Min(3, ModernRequest.Int(req, "dynDecimals", p.DynDecimals)));
            if (req.ContainsKey("dynSign")) p.DynSign = (sbyte)(ModernRequest.Int(req, "dynSign", p.DynSign) < 0 ? -1 : 1);
            if (req.ContainsKey("motorLimitMa")) p.MotorLimitMilliA = (uint)Math.Max(100, ModernRequest.Int(req, "motorLimitMa", (int)p.MotorLimitMilliA));
            if (req.ContainsKey("dacRangeMv")) p.DacRangeMilliV = (ushort)Math.Max(5000, Math.Min(10000, ModernRequest.Int(req, "dacRangeMv", p.DacRangeMilliV)));
            if (req.ContainsKey("dacLimitMv")) p.DacLimitMilliV = (ushort)Math.Max(0, Math.Min(10000, ModernRequest.Int(req, "dacLimitMv", p.DacLimitMilliV)));
            if (req.ContainsKey("dacMismatchMv")) p.DacMismatchMilliV = (ushort)Math.Max(0, Math.Min(10000, ModernRequest.Int(req, "dacMismatchMv", p.DacMismatchMilliV)));
            if (req.ContainsKey("kpX100")) p.KpX100 = (uint)Math.Max(0, ModernRequest.Int(req, "kpX100", (int)p.KpX100));
            if (req.ContainsKey("kiX100")) p.KiX100 = (uint)Math.Max(0, ModernRequest.Int(req, "kiX100", (int)p.KiX100));
            if (req.ContainsKey("kdX100")) p.KdX100 = (uint)Math.Max(0, ModernRequest.Int(req, "kdX100", (int)p.KdX100));
            if (req.ContainsKey("protectMask")) p.ProtectMask = (BoardProtectionMask)ModernRequest.Int(req, "protectMask", (int)p.ProtectMask);
            if (req.ContainsKey("tripNm")) p.TripMilliNm = (uint)Math.Max(0, Math.Round(ModernRequest.Dbl(req, "tripNm", p.TripMilliNm / 1000.0) * 1000));
            if (req.ContainsKey("motorTripC")) p.MotorTripCentiC = (short)Math.Round(ModernRequest.Dbl(req, "motorTripC", p.MotorTripCentiC / 100.0) * 100);
            if (req.ContainsKey("ntcTripC")) p.NtcTripCentiC = (short)Math.Round(ModernRequest.Dbl(req, "ntcTripC", p.NtcTripCentiC / 100.0) * 100);
            if (req.ContainsKey("busMinV")) p.BusMinMilliV = (uint)Math.Max(0, Math.Round(ModernRequest.Dbl(req, "busMinV", p.BusMinMilliV / 1000.0) * 1000));
            if (req.ContainsKey("busMaxV")) p.BusMaxMilliV = (uint)Math.Max(0, Math.Round(ModernRequest.Dbl(req, "busMaxV", p.BusMaxMilliV / 1000.0) * 1000));
            if (req.ContainsKey("busMaxA")) p.BusMaxMilliA = (uint)Math.Max(0, Math.Round(ModernRequest.Dbl(req, "busMaxA", p.BusMaxMilliA / 1000.0) * 1000));
            if (req.ContainsKey("feedforward"))
            {
                var pts = ModernRequest.ParseFeedforward(req["feedforward"]);
                if (pts != null) p.Feedforward = pts;
            }
            var saved = b.ApplyParams(p, persist);
            return Envelope(saved, connectionId);
        }

        static Dictionary<string, object> SerializeParams(BoardV2Params p)
        {
            return new Dictionary<string, object>
            {
                { "loadedFromFlash", p.LoadedFromFlash },
                { "k2StopPressed", p.K2StopPressed },
                { "dynAddress", (int)p.DynAddress },
                { "dynDecimals", (int)p.DynDecimals },
                { "dynSign", (int)p.DynSign },
                { "dynZeroMilliNm", p.DynZeroMilliNm },
                { "motorLimitMa", (int)p.MotorLimitMilliA },
                { "dacRangeMv", (int)p.DacRangeMilliV },
                { "dacLimitMv", (int)p.DacLimitMilliV },
                { "dacMismatchMv", (int)p.DacMismatchMilliV },
                { "kpX100", (int)p.KpX100 },
                { "kiX100", (int)p.KiX100 },
                { "kdX100", (int)p.KdX100 },
                { "protectMask", (int)p.ProtectMask },
                { "tripNm", Math.Round(p.TripMilliNm / 1000.0, 3) },
                { "motorTripC", Math.Round(p.MotorTripCentiC / 100.0, 1) },
                { "ntcTripC", Math.Round(p.NtcTripCentiC / 100.0, 1) },
                { "busMinV", Math.Round(p.BusMinMilliV / 1000.0, 2) },
                { "busMaxV", Math.Round(p.BusMaxMilliV / 1000.0, 2) },
                { "busMaxA", Math.Round(p.BusMaxMilliA / 1000.0, 2) },
                { "feedforward", (p.Feedforward ?? new FeedforwardPoint[0]).Select(pt => new Dictionary<string, object> {
                    { "torqueMnm", (int)pt.TorqueMilliNm }, { "mv", (int)pt.MilliV }
                }).ToArray() }
            };
        }

    }

    internal static class ModernRequest
    {
        public static FeedforwardPoint[] ParseFeedforward(object raw)
        {
            var arr = raw as System.Collections.IEnumerable;
            if (arr == null || raw is string) return null;
            var list = new List<FeedforwardPoint>();
            foreach (var item in arr)
            {
                var d = item as Dictionary<string, object>;
                if (d == null) continue;
                list.Add(new FeedforwardPoint((uint)Math.Max(0, Int(d, "torqueMnm", 0)), (ushort)Math.Max(0, Math.Min(10000, Int(d, "mv", 0)))));
            }
            return list.Take(11).ToArray();
        }

        public static string Str(Dictionary<string, object> d, string k, string def)
        {
            object v; return d != null && d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : def;
        }
        public static int Int(Dictionary<string, object> d, string k, int def)
        {
            object v; if (d != null && d.TryGetValue(k, out v) && v != null) try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); } catch { }
            return def;
        }
        public static double Dbl(Dictionary<string, object> d, string k, double def)
        {
            object v; if (d != null && d.TryGetValue(k, out v) && v != null) try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { }
            return def;
        }
        public static bool Bool(Dictionary<string, object> d, string k, bool def)
        {
            object v; if (d != null && d.TryGetValue(k, out v) && v != null) try { return Convert.ToBoolean(v, CultureInfo.InvariantCulture); } catch { }
            return def;
        }

    }
}
