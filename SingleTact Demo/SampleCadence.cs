using System;
using System.Collections.Generic;

namespace SingleTact_Demo
{
    // Use real sample timestamps against a fixed phase. Restarting a minimum
    // interval at each accepted sample loses rate when polls straddle a deadline.
    internal sealed class SampleCadence
    {
        private readonly double period;
        private readonly Queue<double> recentTimes = new Queue<double>();
        private double nextDeadline;
        private double lastObserved = Double.NegativeInfinity;
        private bool started;

        public SampleCadence(double samplesPerSecond)
        {
            if (Double.IsNaN(samplesPerSecond) || Double.IsInfinity(samplesPerSecond) || samplesPerSecond <= 0)
                throw new ArgumentOutOfRangeException("samplesPerSecond");
            period = 1.0 / samplesPerSecond;
        }

        public void Reset()
        {
            started = false;
            lastObserved = Double.NegativeInfinity;
            recentTimes.Clear();
        }

        public bool TryAccept(double timestamp)
        {
            if (Double.IsNaN(timestamp) || Double.IsInfinity(timestamp) || timestamp <= lastObserved)
                return false;
            lastObserved = timestamp;
            if (!started)
            {
                nextDeadline = timestamp;
                started = true;
            }
            if (timestamp + 1e-9 < nextDeadline)
                return false;

            // Skip missed deadlines rather than emitting catch-up samples.
            double steps = Math.Floor((timestamp - nextDeadline + 1e-9) / period) + 1;
            nextDeadline += steps * period;
            lastAcceptedTime = timestamp;
            recentTimes.Enqueue(timestamp);
            while (recentTimes.Count > 2 && timestamp - recentTimes.Peek() > 2.0)
                recentTimes.Dequeue();
            return true;
        }

        public double MeasuredHertz
        {
            get
            {
                if (recentTimes.Count < 2) return 0;
                double duration = lastAcceptedTime - recentTimes.Peek();
                return duration >= 0.5 ? (recentTimes.Count - 1) / duration : 0;
            }
        }

        // Queue<T> has no inexpensive PeekLast on .NET Framework. The deadline
        // filter only updates this value when a sample is accepted.
        private double lastAcceptedTime;
    }
}
