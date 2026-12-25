using System;
using System.IO;
using System.Linq;
using System.Text;
using BrakeCue.Core;

// Writes stop.json: what the real engine plays, tick by tick, in one made-up stop with default settings.
// The car is the simple model at the end of this file; nothing here was recorded in a sim.
var settings = new BrakeCueSettings();
var engine = new CueEngine(settings);
engine.SetProfile(new CarProfile("example car", settings.SpeedBandWidthKmh));
var car = new ExampleCar();

// Ordinary stops first, so the limit is learned, as it is a few corners into a session.
for (int i = 0; i < 64; i++)
{
    // Just under the limit, then a little too much from a different speed each time,
    // so that every speed band of the drawn stop learns both its decel and its ABS pedal.
    double overBelow = (340 - 40 * (i % 8)) / 3.6;
    car.SpeedMs = overBelow + 60 / 3.6;
    for (int k = 1; car.SpeedMs > 32 / 3.6; k++)
        engine.Update(car.Step(Math.Min(car.SpeedMs < overBelow ? 1.02 : 0.98, k / 20.0) * car.LimitPedal));
    for (int k = 0; k < 120; k++) engine.Update(car.Step(0));
}

// The drawn stop. Pedal as a share of the pedal where this car's ABS starts, by time (s).
// The squeeze is slower than a real one, so that the pulses have time to show.
(double T, double Share)[] pedal =
{
    (0.00, 0.00), (0.20, 0.00), (0.50, 0.62), (0.80, 0.72), (2.20, 0.93), (2.50, 1.00), (2.75, 1.03),
    (3.70, 1.04), (3.85, 0.85), (4.10, 0.78), (4.35, 0.98), (5.58, 0.995), (5.70, 0.80), (6.00, 0.0), (6.20, 0.0),
};
car.SpeedMs = 300 / 3.6;
double start = car.Time;
var json = new StringBuilder("{\n  \"note\": \"Output of docs/images/src/trace: the real engine on a made-up stop, default settings. Not recorded driving.\",\n");
json.Append($"  \"buzzHz\": {settings.BuzzFrequencyHz}, \"thumpHz\": {settings.ThumpFrequencyHz}, \"onset\": {settings.CueOnset}, \"peak\": {settings.CuePeak},\n");
json.Append("  \"columns\": [\"t\", \"pedal\", \"kmh\", \"closeness\", \"cueIntensity\", \"signal\", \"level\", \"hz\", \"limitPedal\"],\n  \"ticks\": [\n");
CueSignal last = CueSignal.None;
bool first = true;
while (true)
{
    double t = car.Time - start;
    if (t > pedal[^1].T) break;
    int i = Math.Max(1, Array.FindIndex(pedal, p => p.T >= t));
    var (a, b) = (pedal[i - 1], pedal[i]);
    double brake = (a.Share + (b.Share - a.Share) * (t - a.T) / (b.T - a.T)) * car.LimitPedal;
    double limitPedal = car.LimitPedal;
    double kmh = car.SpeedMs * 3.6;
    var x = car.Step(brake);
    engine.Update(x);
    var s = engine.State;
    if (s.Signal != last)
        Console.WriteLine($"{t:F2} s  {s.Signal,-9} pedal {brake:P0}  {kmh:F0} km/h  closeness {s.Closeness:F2}  intensity {s.CueIntensity:F2}  trail {s.TrailRatio:F2}  learned {s.LearnedLimit:F1} m/s² (weight {s.LearnedWeight:F1})");
    last = s.Signal;
    json.Append(first ? "" : ",\n").Append(FormattableString.Invariant(
        $"    [{t:F4}, {brake:F4}, {kmh:F1}, {s.Closeness:F3}, {s.CueIntensity:F3}, \"{s.Signal}\", {s.HapticLevel}, {s.HapticFrequency}, {limitPedal:F4}]"));
    first = false;
}
json.Append("\n  ]\n}\n");
File.WriteAllText(args[0], json.ToString());

/// <summary>
/// Decel follows the pedal in a straight line up to the grip limit, where ABS steps in and holds it.
/// Grip rises with speed (downforce), so the pedal the car can take falls as it slows.
/// </summary>
sealed class ExampleCar
{
    public double Time, SpeedMs;
    private const double FullPedalDecel = 40;
    private double Grip => 13 + 0.0012 * SpeedMs * SpeedMs;
    public double LimitPedal => Grip / FullPedalDecel;

    public TelemetrySample Step(double brake)
    {
        double decel = Math.Min(brake * FullPedalDecel, Grip);
        var x = new TelemetrySample
        {
            Time = Time, Brake = brake, SpeedMs = SpeedMs, LongAccel = -decel,
            AbsAvailable = true, AbsActive = brake > LimitPedal, YawRate = 0,
        };
        SpeedMs = Math.Max(0, SpeedMs - decel / 60);
        Time += 1 / 60.0;
        return x;
    }
}
