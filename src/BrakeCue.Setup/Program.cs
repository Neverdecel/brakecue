using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;

namespace BrakeCue.Setup
{
    /// <summary>
    /// BrakeCueSetup.exe [/repair] [/uninstall] [/waitexit] [/restart] [/simhub "dir"]
    ///   /repair    set the haptic devices up again (the settings page's Fix button uses this)
    ///   /uninstall remove BrakeCue and give back what it took off the brake channel
    ///   /waitexit  wait for SimHub to exit first instead of asking to close it
    ///   /restart   start SimHub when done
    /// </summary>
    internal static class Program
    {
        internal static string SimHubDir;

        [STAThread]
        private static int Main(string[] args)
        {
            SimHubDir = ArgValue(args, "/simhub") ?? SimHub.FindInstallDir();
            // Newtonsoft.Json is not shipped with the installer: SimHub has it. Hook this up before any
            // method that uses it is compiled, which is why Run is a separate, non-inlined method.
            AppDomain.CurrentDomain.AssemblyResolve += ResolveFromSimHub;
            return Run(args);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int Run(string[] args)
        {
            var options = new SetupOptions
            {
                Repair = Has(args, "/repair"),
                Uninstall = Has(args, "/uninstall"),
                WaitForExit = Has(args, "/waitexit"),
                Restart = Has(args, "/restart"),
            };
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            int exitCode = app.Run(new MainWindow(options));
            Installer.DeleteSelfOnExit();
            return exitCode;
        }

        private static Assembly ResolveFromSimHub(object sender, ResolveEventArgs e)
        {
            string name = new AssemblyName(e.Name).Name;
            if (SimHubDir == null || name != "Newtonsoft.Json") return null;
            string path = Path.Combine(SimHubDir, name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        }

        private static bool Has(string[] args, string flag)
        {
            return args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
        }

        private static string ArgValue(string[] args, string flag)
        {
            int i = Array.FindIndex(args, a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
    }

    internal sealed class SetupOptions
    {
        public bool Repair { get; set; }
        public bool Uninstall { get; set; }
        public bool WaitForExit { get; set; }
        public bool Restart { get; set; }
    }
}
