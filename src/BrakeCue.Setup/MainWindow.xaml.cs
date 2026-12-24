using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using BrakeCue.Core;

namespace BrakeCue.Setup
{
    public partial class MainWindow : Window
    {
        private readonly SetupOptions _options;
        private Installer _installer;
        private bool _busy;

        internal MainWindow(SetupOptions options)
        {
            _options = options;
            InitializeComponent();
            TitleText.Text = "BrakeCue " + Installer.Version;
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            UseSimHub(Program.SimHubDir);
            if (_installer == null) return;
            if (_options.Repair) await RunAsync("Repairing the pedal setup", i => { if (!i.ConfigureDevices()) throw new InvalidOperationException("not every device could be set up"); });
            else if (_options.Uninstall) OnUninstall(this, null);
        }

        private void UseSimHub(string dir)
        {
            Program.SimHubDir = dir;
            _installer = dir == null ? null : new Installer(dir, AppendLog);
            Refresh();
        }

        /// <summary>Shows what is installed and what each device needs.</summary>
        private void Refresh()
        {
            if (_installer == null)
            {
                SimHubText.Text = "SimHub not found. Install SimHub first, or point to its folder.";
                DevicesText.Text = "";
                InstallButton.IsEnabled = RepairButton.IsEnabled = UninstallButton.IsEnabled = false;
                return;
            }

            var version = SimHub.InstalledVersion();
            string installed = _installer.InstalledPluginVersion();
            SimHubText.Text = _installer.SimHubDir + (version != null ? "  ·  SimHub " + version : "")
                + (version != null && version < SimHub.TestedVersion ? "  ·  older than tested (" + SimHub.TestedVersion + "), please update SimHub" : "")
                + Environment.NewLine + (installed == null ? "BrakeCue is not installed yet." : "BrakeCue " + installed + " is installed.");

            var devices = _installer.Scan();
            var text = new StringBuilder();
            foreach (var d in devices)
            {
                if (!d.Supported) { text.AppendLine("–  " + d.Device.DeviceTypeName + ": not set up automatically"); continue; }
                if (d.Error != null) { text.AppendLine("✗  " + d.Device.DeviceTypeName + ": " + d.Error); continue; }
                foreach (var p in d.Profiles)
                    text.AppendLine((p.Ok ? "✓  " : "!  ") + d.Device.Type.Name + ", profile \"" + p.Name + "\": " + p.Describe());
            }
            if (devices.Count(d => d.Supported) == 0)
                text.AppendLine("No Simagic haptic pedals found in SimHub. BrakeCue still installs; set up its effect by hand on your pedal or shaker (see the guide).");
            DevicesText.Text = text.ToString().TrimEnd();

            bool hasDevice = devices.Any(d => d.Supported);
            ConfigureBox.IsEnabled = hasDevice;
            if (!hasDevice) ConfigureBox.IsChecked = false;

            // Ask about telemetry once, and only if there is a server to send to; a reinstall keeps the answer.
            var consent = TelemetryConfig.Load(_installer.DataDir).Consent;
            ConsentPanel.Visibility = consent.HasValue || !TelemetryConfig.Available ? Visibility.Collapsed : Visibility.Visible;

            InstallButton.Content = installed == null ? "Install" : installed == Installer.Version ? "Reinstall" : "Update to " + Installer.Version;
            RepairButton.IsEnabled = installed != null && hasDevice;
            UninstallButton.IsEnabled = installed != null || _installer.HasJournal;
            UpdateInstallEnabled();
        }

        private void UpdateInstallEnabled()
        {
            bool answered = ConsentPanel.Visibility != Visibility.Visible || ConsentYes.IsChecked == true || ConsentNo.IsChecked == true;
            InstallButton.IsEnabled = _installer != null && answered && !_busy;
            InstallButton.ToolTip = answered ? null : "Choose whether to send telemetry first.";
        }

        private void OnConsentChanged(object sender, RoutedEventArgs e)
        {
            UpdateInstallEnabled();
        }

        private void OnBrowse(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "SimHub|SimHubWPF.exe", Title = "Find SimHubWPF.exe" };
            if (dlg.ShowDialog(this) == true) UseSimHub(Path.GetDirectoryName(dlg.FileName));
        }

        private async void OnInstall(object sender, RoutedEventArgs e)
        {
            bool configure = ConfigureBox.IsChecked == true;
            bool? consent = ConsentPanel.Visibility == Visibility.Visible ? ConsentYes.IsChecked == true : (bool?)null;
            await RunAsync("Installing", i => i.Install(configure, consent));
        }

        private async void OnRepair(object sender, RoutedEventArgs e)
        {
            await RunAsync("Repairing the pedal setup", i => { if (!i.ConfigureDevices()) throw new InvalidOperationException("not every device could be set up"); });
        }

        private async void OnUninstall(object sender, RoutedEventArgs e)
        {
            var answer = MessageBox.Show(this,
                "Remove BrakeCue and give the brake pedal back to the effects it took it from?\n\nAlso delete learned data, recordings and unsent telemetry?",
                "Uninstall BrakeCue", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.No);
            if (answer == MessageBoxResult.Cancel) return;
            await RunAsync("Uninstalling", i => i.Uninstall(answer == MessageBoxResult.Yes));
        }

        private void OnStartSimHub(object sender, RoutedEventArgs e)
        {
            SimHub.Start(_installer.SimHubDir);
            Close();
        }

        /// <summary>Closes SimHub (it rewrites device settings on exit), runs the step, and offers SimHub back.</summary>
        private async Task RunAsync(string title, Action<Installer> step)
        {
            if (_busy || _installer == null) return;
            _busy = true;
            InstallButton.IsEnabled = RepairButton.IsEnabled = UninstallButton.IsEnabled = BrowseButton.IsEnabled = false;
            bool wasRunning = SimHub.IsRunning;
            bool ok = false;
            try
            {
                if (!await EnsureSimHubClosed()) return;
                AppendLog(title + "…");
                var installer = _installer;
                await Task.Run(() => step(installer));
                ok = true;
                if (installer.Notice != null) MessageBox.Show(this, installer.Notice, "BrakeCue setup", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                AppendLog("Failed: " + ex.Message);
                MessageBox.Show(this, ex.Message + "\n\nDetails are in the log below and in setup.log.", "BrakeCue setup", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                _busy = false;
                BrowseButton.IsEnabled = true;
                Refresh();
            }

            if (ok && (_options.Restart || wasRunning) && !_options.Uninstall)
            {
                AppendLog(_installer.InstalledPluginVersion() == null ? "Starting SimHub."
                    : "Starting SimHub. If it asks whether to enable the BrakeCue plugin, answer yes.");
                SimHub.Start(_installer.SimHubDir);
                if (_options.Repair) { await Task.Delay(1500); Close(); }
            }
            else if (!SimHub.IsRunning)
            {
                // Also after a failure: we may have closed SimHub, or the settings page did for a repair.
                StartButton.Visibility = Visibility.Visible;
            }
        }

        private async Task<bool> EnsureSimHubClosed()
        {
            if (!SimHub.IsRunning) return true;
            if (_options.WaitForExit)
            {
                AppendLog("Waiting for SimHub to exit…");
                if (await Task.Run(() => SimHub.WaitForExit(TimeSpan.FromSeconds(60)))) return true;
            }
            else if (MessageBox.Show(this, "SimHub has to close while BrakeCue is set up. It saves its settings and is started again afterwards.\n\nClose SimHub now?",
                         "BrakeCue setup", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK)
            {
                return false;
            }
            else
            {
                AppendLog("Closing SimHub…");
                if (await Task.Run(() => SimHub.Close(TimeSpan.FromSeconds(20)))) return true;
            }

            // Set to minimise to the tray, or busy: the user has to exit it.
            while (SimHub.IsRunning)
            {
                if (MessageBox.Show(this, "SimHub is still running. Exit it from its icon in the system tray (right-click → Exit), then press OK.",
                        "BrakeCue setup", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
                    return false;
                await Task.Run(() => SimHub.WaitForExit(TimeSpan.FromSeconds(5)));
            }
            return true;
        }

        private void AppendLog(string line)
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => AppendLog(line))); return; }
            LogBox.AppendText(line + Environment.NewLine);
            LogBox.ScrollToEnd();
        }
    }
}
