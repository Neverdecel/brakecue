using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using BrakeCue.Core;

namespace BrakeCue.Setup
{
    public partial class MainWindow : Window
    {
        private const string GuideUrl = "https://github.com/Neverdecel/brakecue/blob/main/docs/haptic-setup.md";

        private readonly SetupOptions _options;
        private Installer _installer;
        private bool _busy;

        internal MainWindow(SetupOptions options)
        {
            _options = options;
            InitializeComponent();
            TitleText.Text = "BrakeCue " + Installer.Version;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            UseSimHub(Program.SimHubDir);
            if (_installer == null) return;
            if (_options.Uninstall) OnUninstall(this, null);
        }

        private void UseSimHub(string dir)
        {
            Program.SimHubDir = dir;
            _installer = dir == null ? null : new Installer(dir, AppendLog);
            Refresh();
        }

        /// <summary>Shows what is installed.</summary>
        private void Refresh()
        {
            if (_installer == null)
            {
                SimHubText.Text = "SimHub not found. Install SimHub first, or point to its folder.";
                InstallButton.IsEnabled = UninstallButton.IsEnabled = false;
                return;
            }

            var version = SimHub.InstalledVersion();
            string installed = _installer.InstalledPluginVersion();
            SimHubText.Text = _installer.SimHubDir + (version != null ? "  ·  SimHub " + version : "")
                + (version != null && version < SimHub.TestedVersion ? "  ·  older than tested (" + SimHub.TestedVersion + "), please update SimHub" : "")
                + Environment.NewLine + (installed == null ? "BrakeCue is not installed yet." : "BrakeCue " + installed + " is installed.");

            // Ask about telemetry once, and only if there is a server to send to; a reinstall keeps the answer.
            var consent = TelemetryConfig.Load(_installer.DataDir).Consent;
            ConsentPanel.Visibility = consent.HasValue || !TelemetryConfig.Available ? Visibility.Collapsed : Visibility.Visible;

            InstallButton.Content = installed == null ? "Install" : installed == Installer.Version ? "Reinstall" : "Update to " + Installer.Version;
            UninstallButton.IsEnabled = installed != null;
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
            bool? consent = ConsentPanel.Visibility == Visibility.Visible ? ConsentYes.IsChecked == true : (bool?)null;
            if (!await RunAsync("Installing", i => i.Install(consent))) return;
            AppendLog("Next: when SimHub asks whether to enable the BrakeCue plugin, answer yes. Then add the brake effect, as described above. If you already have it, it is unchanged.");
        }

        private void OnGuide(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo(GuideUrl) { UseShellExecute = true }); }
            catch (Exception) { AppendLog("The guide is at " + GuideUrl); }
        }

        private async void OnUninstall(object sender, RoutedEventArgs e)
        {
            string effects = _installer.HasOldSetup
                ? "An older BrakeCue set up your pedals. This removes the effect it added and puts back what it took off the brake."
                : "Your pedal settings are not changed.";
            var answer = MessageBox.Show(this,
                "Remove BrakeCue?\n\n" + effects + " A BrakeCue effect you added stays in SimHub: you can delete it, and switch back on what you took off the brake.\n\nAlso delete learned data, recordings and unsent telemetry?",
                "Uninstall BrakeCue", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.No);
            if (answer == MessageBoxResult.Cancel) return;
            await RunAsync("Uninstalling", i => i.Uninstall(answer == MessageBoxResult.Yes));
        }

        private void OnStartSimHub(object sender, RoutedEventArgs e)
        {
            SimHub.Start(_installer.SimHubDir);
            Close();
        }

        /// <summary>
        /// Closes SimHub (it holds the plugin DLL open), runs the step, and offers SimHub back. True when the step was done.
        /// </summary>
        private async Task<bool> RunAsync(string title, Action<Installer> step)
        {
            if (_busy || _installer == null) return false;
            _busy = true;
            InstallButton.IsEnabled = UninstallButton.IsEnabled = BrowseButton.IsEnabled = false;
            bool wasRunning = SimHub.IsRunning;
            bool ok = false;
            try
            {
                if (!await EnsureSimHubClosed()) return false;
                AppendLog(title + "…");
                var installer = _installer;
                await Task.Run(() => step(installer));
                ok = true;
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

            if (ok && wasRunning && !_options.Uninstall)
            {
                AppendLog("Starting SimHub.");
                SimHub.Start(_installer.SimHubDir);
            }
            else if (ok)
            {
                StartButton.Visibility = Visibility.Visible;
            }
            return ok;
        }

        private async Task<bool> EnsureSimHubClosed()
        {
            if (!SimHub.IsRunning) return true;
            if (MessageBox.Show(this, "SimHub has to close before the BrakeCue plugin can be replaced or removed.\n\nClose SimHub now?",
                    "BrakeCue setup", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK)
            {
                return false;
            }
            AppendLog("Closing SimHub…");
            if (await Task.Run(() => SimHub.Close(TimeSpan.FromSeconds(20)))) return true;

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
