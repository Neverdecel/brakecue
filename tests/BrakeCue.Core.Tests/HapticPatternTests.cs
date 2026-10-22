using System.Collections.Generic;
using System.Linq;
using BrakeCue.Core;
using Xunit;

namespace BrakeCue.Core.Tests
{
    public class HapticPatternTests
    {
        private static List<double> Play(CueSignal signal, double intensity, double seconds)
        {
            var s = new BrakeCueSettings();
            var p = new HapticPattern();
            var levels = new List<double>();
            for (int i = 0; i < seconds * 60; i++)
            {
                p.Render(signal, intensity, i / 60.0, s);
                levels.Add(p.Level);
            }
            return levels;
        }

        private static int Pulses(List<double> levels)
        {
            int n = levels[0] > 0 ? 1 : 0;
            for (int i = 1; i < levels.Count; i++) if (levels[i] > 0 && levels[i - 1] == 0) n++;
            return n;
        }

        [Fact]
        public void ApproachPulsesSpeedUpTowardsTheLimit()
        {
            int far = Pulses(Play(CueSignal.Approach, 0, 2));
            int near = Pulses(Play(CueSignal.Approach, 1, 2));
            Assert.InRange(far, 3, 5);   // ~2 per second
            Assert.InRange(near, 14, 17); // ~8 per second
        }

        [Fact]
        public void StrengthNeverCarriesMeaning()
        {
            var s = new BrakeCueSettings();
            var levels = Play(CueSignal.Approach, 0.3, 2).Concat(Play(CueSignal.Approach, 0.9, 2)).Concat(Play(CueSignal.AtLimit, 0, 1));
            Assert.All(levels, l => Assert.Contains(l, new[] { 0.0, s.BuzzStrength }));
        }

        [Fact]
        public void AtLimitIsSteadyAndStartsAtOnce()
        {
            Assert.All(Play(CueSignal.AtLimit, 0, 1), l => Assert.True(l > 0));
            Assert.True(Play(CueSignal.Approach, 0, 0.1)[0] > 0);
        }

        [Fact]
        public void EaseOffIsADoublePulse()
        {
            var levels = Play(CueSignal.EaseOff, 0, 0.45);
            Assert.Equal(2, Pulses(levels));
            Assert.Equal(4, Pulses(Play(CueSignal.EaseOff, 0, 0.9)));
        }

        [Fact]
        public void OverLimitUsesTheThump()
        {
            var s = new BrakeCueSettings();
            var p = new HapticPattern();
            p.Render(CueSignal.OverLimit, 0, 0, s);
            Assert.Equal(s.ThumpStrength, p.Level);
            Assert.Equal(s.ThumpFrequencyHz, p.Frequency);
        }
    }
}
