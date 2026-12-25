using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;

namespace BrakeCue.Setup
{
    /// <summary>
    /// BrakeCueSetup.exe [/uninstall] [/simhub "dir"]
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
                Uninstall = Has(args, "/uninstall"),
            };
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            return app.Run(new MainWindow(options));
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
        public bool Uninstall { get; set; }
    }
}
