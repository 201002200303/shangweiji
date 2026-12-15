using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace MotorWorkbench
{
    // Count distinct observations in the last second, including samples batched by USB.
    internal sealed class ChannelReading
    {
        readonly Queue<long> ticks=new Queue<long>();
        long stamp, key;
        double value;
        int age;
        void Trim(long now) { while(ticks.Count>0 && now-ticks.Peek()>=Stopwatch.Frequency) ticks.Dequeue(); }
        internal void Add(long now,long id,double sample,int delay)
        {
            if(delay==BoardSample.UnknownAge)return;
            Trim(now);
            if(stamp==0 || key!=id) ticks.Enqueue(now);
            key=id; stamp=now; value=sample; age=delay;
        }
        internal sealed class Reading {public double? value;public int updateHz;public long? ageMs;}
        internal Reading View()
        {
            long now=Stopwatch.GetTimestamp(); Trim(now);
            return new Reading {value=stamp==0?(double?)null:value,updateHz=ticks.Count,
                ageMs=stamp==0?(long?)null:age+(now-stamp)*1000/Stopwatch.Frequency};
        }
    }
}
