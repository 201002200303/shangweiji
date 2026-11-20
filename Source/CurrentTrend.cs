using System;
using System.Collections.Generic;

namespace MotorWorkbench
{
    // Display only. Raw values, timestamps and tracking statistics stay with the run.
    internal sealed class CurrentTrend
    {
        public const double WindowSeconds = .05;
        private const int Capacity = 1600;
        private readonly List<Bucket> buckets = new List<Bucket>();
        private double? origin;
        private long slot;
        private bool gap;
        public bool Combined { get; private set; }
        public IReadOnlyList<Bucket> Buckets { get { return buckets; } }

        public void Add(double time, double? value)
        {
            if (!value.HasValue) { gap = true; return; }
            if (!origin.HasValue) origin = time;
            long nextSlot = (long)Math.Floor((time - origin.Value) / WindowSeconds + 1e-8);
            var point = new Bucket(time, value.Value, gap);
            if (buckets.Count > 0 && slot == nextSlot && !gap)
                buckets[buckets.Count - 1] = buckets[buckets.Count - 1].Combine(point);
            else
                buckets.Add(point);
            slot = nextSlot;
            gap = false;
            if (buckets.Count < Capacity) return;
            for (int i = 0; i < Capacity / 2; i++)
                buckets[i] = buckets[i * 2].Combine(buckets[i * 2 + 1]);
            buckets.RemoveRange(Capacity / 2, Capacity / 2);
            Combined = true;
        }

        internal struct Bucket
        {
            private long count;
            private double sum, timeSum;
            public double Low, High, FirstTime, LastTime;
            public bool GapBefore, ContainsGap;
            public double Average { get { return sum / count; } }
            public double Time { get { return timeSum / count; } }

            public Bucket(double time, double value, bool gap)
            {
                count = 1;
                sum = Low = High = value;
                timeSum = FirstTime = LastTime = time;
                GapBefore = gap;
                ContainsGap = false;
            }

            public Bucket Combine(Bucket next)
            {
                return new Bucket
                {
                    count = count + next.count, sum = sum + next.sum, timeSum = timeSum + next.timeSum,
                    Low = Math.Min(Low, next.Low), High = Math.Max(High, next.High),
                    FirstTime = FirstTime, LastTime = next.LastTime,
                    GapBefore = GapBefore, ContainsGap = ContainsGap || next.GapBefore || next.ContainsGap
                };
            }
        }
    }
}
