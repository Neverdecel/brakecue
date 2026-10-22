using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using BrakeCue.Core;

namespace BrakeCuePlugin
{
    public partial class SettingsControl : UserControl
    {
        private static readonly Brush OverLimitOn = new SolidColorBrush(Color.FromRgb(0xE5, 0x39, 0x35));
        private static readonly Brush OverLimitOff = new SolidColorBrush(Color.FromArgb(0x40, 0x80, 0x80, 0x80));

        private readonly BrakeCue _plugin;
        private readonly DispatcherTimer _timer;
        private TextBlock _learnedOnset;
        private TextBlock _learnedPeak;
        private int _tick;

        /// <summary>One row of the per-car band table.</summary>
        public sealed class BandRow
        {
            public int BandStartKmh { get; set; }
            public string Band { get; set; }
            public int Samples { get; set; }
            public double PeakDecel { get; set; }
            public double LimitDecel { get; set; }
            public double LimitBrake { get; set; }
            public int LimitSamples { get; set; }
            public string Onset { get; set; }
            public string Peak { get; set; }
            public double Score { get; set; }
        }

        public SettingsControl()
        {
            InitializeComponent();
        }

        public SettingsControl(BrakeCue plugin) : this()
        {
            _plugin = plugin;
            var s = plugin.Settings;

            Bind(LearningEnabledBox, CheckBox.IsCheckedProperty, nameof(BrakeCueSettings.LearningEnabled));
            Bind(TrailLayerBox, CheckBox.IsCheckedProperty, nameof(BrakeCueSettings.TrailLayerEnabled));

            AddNumber(HapticPanel, "Buzz frequency (Hz)", nameof(BrakeCueSettings.BuzzFrequencyHz), "Approaching the limit. Higher feels finer.");
            AddNumber(HapticPanel, "Buzz strength (0..100)", nameof(BrakeCueSettings.BuzzStrength), "At the cue peak; it fades in from the onset.");
            AddNumber(HapticPanel, "Thump frequency (Hz)", nameof(BrakeCueSettings.ThumpFrequencyHz), "Past the limit (ABS / lockup). Keep it well below the buzz.");
            AddNumber(HapticPanel, "Thump strength (0..100)", nameof(BrakeCueSettings.ThumpStrength), "");
            AddNumber(HapticPanel, "Silent below (m/s)", nameof(BrakeCueSettings.MinCueSpeedMs), "No cue at a crawl (8 m/s ≈ 29 km/h); the cue is also always silent in the pit lane.");

            _learnedOnset = AddCueRow(CuePanel, "Cue onset", nameof(BrakeCueSettings.OverrideCueOnset), nameof(BrakeCueSettings.ManualCueOnset));
            _learnedPeak = AddCueRow(CuePanel, "Cue peak", nameof(BrakeCueSettings.OverrideCuePeak), nameof(BrakeCueSettings.ManualCuePeak));
            AddNumber(CuePanel, "Default onset", nameof(BrakeCueSettings.DefaultCueOnset), "Used until a band has enough zones to learn its own.");
            AddNumber(CuePanel, "Default peak", nameof(BrakeCueSettings.DefaultCuePeak), "Used until a band has enough zones to learn its own.");

            AddNumber(LearningPanel, "Learning rate", nameof(BrakeCueSettings.LearningRate), "Fraction of the way a cue threshold moves towards a good zone's value.");
            AddNumber(LearningPanel, "Max step per zone", nameof(BrakeCueSettings.MaxStepPerZone), "Hard cap on threshold change per zone.");
            AddNumber(LearningPanel, "Min zones per band", nameof(BrakeCueSettings.MinSamplesPerBand), "Before this, a band uses defaults and the gain-based Closeness only.");
            AddNumber(LearningPanel, "Full-trust zones", nameof(BrakeCueSettings.FullTrustSamples), "Zones at which the learned limit fully replaces the gain-based Closeness.");
            AddNumber(LearningPanel, "Speed band width (km/h)", nameof(BrakeCueSettings.SpeedBandWidthKmh), "Applies on the next car load. A car learned with another width starts over (old file kept as .bak).");
            AddNumber(LearningPanel, "Good-zone percentile", nameof(BrakeCueSettings.GoodZonePercentile), "Only zones scoring at or above this share of the band's recent zones adjust the cue.");
            AddNumber(LearningPanel, "Near-peak fraction", nameof(BrakeCueSettings.NearPeakFraction), "Decel at or above this fraction of the limit counts as 'near peak' when scoring a zone.");
            AddNumber(LearningPanel, "Onset decel fraction", nameof(BrakeCueSettings.OnsetDecelFraction), "Where in the stop the cue onset is sampled from.");

            AddNumber(DetectionPanel, "Zone start brake", nameof(BrakeCueSettings.ZoneStartBrake), "Brake input (0..1) that starts a braking zone.");
            AddNumber(DetectionPanel, "Zone end brake", nameof(BrakeCueSettings.ZoneEndBrake), "Brake input (0..1) that ends it.");
            AddNumber(DetectionPanel, "Zone min speed (m/s)", nameof(BrakeCueSettings.ZoneMinSpeedMs), "");
            AddNumber(DetectionPanel, "Gain min brake", nameof(BrakeCueSettings.GainMinBrake), "Pedal below this is bite / deadzone and not used for the gain.");
            AddNumber(DetectionPanel, "Gain brake step", nameof(BrakeCueSettings.GainBrakeStep), "Pedal increase between two gain measurements.");
            AddNumber(DetectionPanel, "Gain smoothing", nameof(BrakeCueSettings.GainSmoothing), "EMA factor, 0..1. Higher reacts faster, lower is smoother.");
            AddNumber(DetectionPanel, "Lockup drop (m/s²)", nameof(BrakeCueSettings.LockupDropMs2), "Non-ABS cars: decel drop with the pedal held that means lockup.");
            AddNumber(DetectionPanel, "Lockup drop fraction", nameof(BrakeCueSettings.LockupDropFraction), "Same, as a fraction of the recent decel. Both must be exceeded.");
            AddNumber(DetectionPanel, "Lockup window (s)", nameof(BrakeCueSettings.LockupWindowSec), "");
            AddNumber(DetectionPanel, "Over-limit hold (s)", nameof(BrakeCueSettings.OverLimitHoldSec), "Minimum length of the over-limit thump.");
            AddNumber(DetectionPanel, "Fallback brake threshold", nameof(BrakeCueSettings.FallbackBrakeThreshold), "Limit pedal when no decel channel exists and nothing is learned.");
            AddNumber(DetectionPanel, "Min zone length (s)", nameof(BrakeCueSettings.MinZoneDurationSec), "Shorter zones are not learned from.");
            AddNumber(DetectionPanel, "Max plausible decel (m/s²)", nameof(BrakeCueSettings.MaxPlausibleDecelMs2), "Above this the zone is treated as contact.");
            AddNumber(DetectionPanel, "Max yaw rate (rad/s)", nameof(BrakeCueSettings.MaxYawRate), "Above this the zone is treated as a spin.");

            _timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
            _timer.Tick += (o, e) => RefreshLive();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_plugin == null) return;
            _plugin.CarChanged += OnPluginCarChanged;
            RefreshCars();
            _timer.Start();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            if (_plugin == null) return;
            _timer.Stop();
            _plugin.CarChanged -= OnPluginCarChanged;
            _plugin.SaveSettings();
        }

        private void OnPluginCarChanged()
        {
            Dispatcher.BeginInvoke(new Action(RefreshCars));
        }

        private void RefreshLive()
        {
            var st = _plugin.SnapshotState();
            string car = string.IsNullOrEmpty(_plugin.CurrentCarId) ? "no car" : _plugin.CurrentCarId;
            string game = string.IsNullOrEmpty(_plugin.CurrentGame) ? "no game" : _plugin.CurrentGame;
            LiveHeader.Text = game + " · " + car + " · decel channel: " + _plugin.DecelChannel;

            ClosenessBar.Value = st.Closeness;
            ClosenessText.Text = st.Closeness.ToString("F2", CultureInfo.CurrentCulture);
            CueBar.Value = st.CueIntensity;
            CueText.Text = st.CueIntensity.ToString("F2", CultureInfo.CurrentCulture);
            OverLimitLamp.Background = st.OverLimit ? OverLimitOn : OverLimitOff;

            LiveDetails.Text = string.Format(CultureInfo.CurrentCulture,
                "Source {0,-13} In zone {1,-5}  Decel {2,6:F1} m/s²  Gain {3,6:F1} / peak {4,6:F1}\n" +
                "Band {5,4} km/h  Zones {6,4}  Learned limit {7,5:F1} m/s² @ {8:P0} pedal  Weight {9:F2}  Trail {10:F2}\n" +
                "Onset {11:F2}  Peak {12:F2}  Last zone score {13:F2} {14}  Zones learned {15}",
                st.Source, st.InZone, st.Decel, st.DecelGain, st.PeakGain,
                st.SpeedBand, st.BandSamples, st.LearnedLimit, st.LearnedLimitBrake, st.LearnedWeight, st.TrailRatio,
                st.CueOnset, st.CuePeak, st.ZoneScore,
                string.IsNullOrEmpty(st.LastZoneRejectReason) ? "" : "(not learned: " + st.LastZoneRejectReason + ")",
                st.ZonesLearned);

            _learnedOnset.Text = "learned here: " + LearnedText(st, b => b.CueOnset);
            _learnedPeak.Text = "learned here: " + LearnedText(st, b => b.CuePeak);

            // The band table changes only when a zone ends; refreshing it every 2 s is plenty.
            if (++_tick % 20 == 0 && CarBox.SelectedItem as string == _plugin.CurrentCarId)
                RefreshBands();
        }

        private string LearnedText(CueState st, Func<BandStats, double?> pick)
        {
            if (string.IsNullOrEmpty(_plugin.CurrentCarId)) return "—";
            var p = _plugin.SnapshotProfile(_plugin.CurrentCarId);
            var b = p?.FindBand(st.SpeedBand);
            if (b == null || !pick(b).HasValue) return "—";
            string v = pick(b).Value.ToString("F2", CultureInfo.CurrentCulture);
            return b.Samples >= _plugin.Settings.MinSamplesPerBand ? v : v + " (not enough zones yet)";
        }

        private void RefreshCars()
        {
            var cars = new List<string>(_plugin.Store.ListCars());
            string current = _plugin.CurrentCarId;
            if (!string.IsNullOrEmpty(current) && !cars.Contains(current)) cars.Insert(0, current);

            string selected = CarBox.SelectedItem as string;
            CarBox.ItemsSource = cars;
            if (selected != null && cars.Contains(selected)) CarBox.SelectedItem = selected;
            else if (!string.IsNullOrEmpty(current)) CarBox.SelectedItem = current;
            else if (cars.Count > 0) CarBox.SelectedIndex = 0;
            RefreshBands();
        }

        private void RefreshBands()
        {
            string car = CarBox.SelectedItem as string;
            if (string.IsNullOrEmpty(car))
            {
                BandGrid.ItemsSource = null;
                CarSummary.Text = "No learned data yet. Drive a few laps in iRacing.";
                return;
            }

            var p = _plugin.SnapshotProfile(car);
            int minSamples = _plugin.Settings.MinSamplesPerBand;
            BandGrid.ItemsSource = p.Bands.Select(b => new BandRow
            {
                BandStartKmh = b.BandStartKmh,
                Band = b.BandStartKmh + "–" + (b.BandStartKmh + p.SpeedBandWidthKmh),
                Samples = b.Samples,
                PeakDecel = b.PeakDecel,
                LimitDecel = b.LimitDecel,
                LimitBrake = b.LimitBrake,
                LimitSamples = b.LimitSamples,
                Onset = Format(b.CueOnset, b.Samples >= minSamples),
                Peak = Format(b.CuePeak, b.Samples >= minSamples),
                Score = b.RecentScores.Count > 0 ? b.RecentScores.Average() : 0,
            }).ToList();
            CarSummary.Text = string.Format(CultureInfo.CurrentCulture, "{0} zones learned, {1} km/h bands{2}.",
                p.ZonesLearned, p.SpeedBandWidthKmh, car == _plugin.CurrentCarId ? ", active car" : "");
        }

        private static string Format(double? v, bool trusted)
        {
            if (!v.HasValue) return "—";
            string s = v.Value.ToString("F2", CultureInfo.CurrentCulture);
            return trusted ? s : s + " *";
        }

        private void OnCarSelected(object sender, SelectionChangedEventArgs e)
        {
            RefreshBands();
        }

        private void OnTestBuzz(object sender, RoutedEventArgs e)
        {
            _plugin?.StartTest(thump: false);
        }

        private void OnTestThump(object sender, RoutedEventArgs e)
        {
            _plugin?.StartTest(thump: true);
        }

        private void OnRefreshCars(object sender, RoutedEventArgs e)
        {
            RefreshCars();
        }

        private void OnResetBand(object sender, RoutedEventArgs e)
        {
            string car = CarBox.SelectedItem as string;
            var row = BandGrid.SelectedItem as BandRow;
            if (string.IsNullOrEmpty(car) || row == null) return;
            if (MessageBox.Show("Forget everything learned for " + car + " in the " + row.Band + " km/h band?",
                    "BrakeCue", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _plugin.ResetBand(car, row.BandStartKmh);
            RefreshBands();
        }

        private void OnResetCar(object sender, RoutedEventArgs e)
        {
            string car = CarBox.SelectedItem as string;
            if (string.IsNullOrEmpty(car)) return;
            if (MessageBox.Show("Forget everything learned for " + car + "?",
                    "BrakeCue", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _plugin.ResetCar(car);
            RefreshCars();
        }

        private void Bind(FrameworkElement target, DependencyProperty dp, string path)
        {
            target.SetBinding(dp, new Binding(path)
            {
                Source = _plugin.Settings,
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
            });
        }

        private TextBox NumberBox(string path)
        {
            var box = new TextBox { Width = 80, VerticalAlignment = VerticalAlignment.Center };
            box.SetBinding(TextBox.TextProperty, new Binding(path)
            {
                Source = _plugin.Settings,
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.LostFocus,
                ValidatesOnExceptions = true,
            });
            return box;
        }

        private void AddNumber(Panel panel, string label, string path, string hint)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var box = NumberBox(path);
            Grid.SetColumn(box, 1);
            row.Children.Add(box);
            var help = new TextBlock { Text = hint, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(help, 2);
            row.Children.Add(help);
            panel.Children.Add(row);
        }

        /// <summary>Learned value (read-only) next to a manual override checkbox and value.</summary>
        private TextBlock AddCueRow(Panel panel, string label, string overridePath, string manualPath)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });

            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });

            var learned = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.8 };
            Grid.SetColumn(learned, 1);
            row.Children.Add(learned);

            var manual = new CheckBox { Content = "Manual", VerticalAlignment = VerticalAlignment.Center };
            Bind(manual, CheckBox.IsCheckedProperty, overridePath);
            Grid.SetColumn(manual, 2);
            row.Children.Add(manual);

            var box = NumberBox(manualPath);
            box.SetBinding(IsEnabledProperty, new Binding("IsChecked") { Source = manual });
            Grid.SetColumn(box, 3);
            row.Children.Add(box);

            panel.Children.Add(row);
            return learned;
        }
    }
}
