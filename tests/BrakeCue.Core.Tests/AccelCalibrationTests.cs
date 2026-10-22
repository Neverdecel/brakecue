using System;
using BrakeCue.Core;
using Xunit;

namespace BrakeCue.Core.Tests
{
    public class AccelCalibrationTests
    {
        /// <summary>Brakes at 10 m/s² then accelerates at 5 m/s², with the raw channel as given.</summary>
        private static AccelCalibration Drive(Func<double, double> raw, int laps = 3)
        {
            var c = new AccelCalibration();
            var rng = new Random(1);
            double t = 0, v = 60;
            for (int lap = 0; lap < laps; lap++)
            {
                foreach (double a in new[] { -10.0, 5.0, 0.0 })
                {
                    for (int i = 0; i < 120; i++, t += 1 / 60.0)
                    {
                        v += a / 60.0;
                        double noise = (rng.NextDouble() - 0.5) * 2;
                        c.Add(t, v + 0.05 * (rng.NextDouble() - 0.5), raw(a) + noise);
                    }
                }
            }
            return c;
        }

        [Fact]
        public void FindsAFlippedAxis()
        {
            Assert.Equal(-1.0, Drive(a => -a).Factor);
        }

        [Fact]
        public void FindsAForwardAxis()
        {
            Assert.Equal(1.0, Drive(a => a).Factor);
        }

        [Fact]
        public void FindsAChannelInG()
        {
            var factor = Drive(a => -a / 9.80665).Factor;
            Assert.NotNull(factor);
            Assert.Equal(-9.80665, factor.Value, 3);
        }

        [Fact]
        public void RefusesAChannelItDoesNotUnderstand()
        {
            Assert.Null(Drive(a => 3 * a).Factor);
            Assert.Null(Drive(a => 0).Factor);
        }

        [Fact]
        public void IgnoresCruising()
        {
            var c = new AccelCalibration();
            for (int i = 0; i < 2000; i++) c.Add(i / 60.0, 50, 7);
            Assert.Null(c.Factor);
        }
    }
}
