using System;

// Installer.cs is compiled into the tests. These types win over the framework's, so a test run never
// touches the real registry (on Windows it would delete the entry of an installed BrakeCue).
namespace Microsoft.Win32
{
    internal enum RegistryValueKind { DWord }

    internal sealed class RegistryKey : IDisposable
    {
        public RegistryKey CreateSubKey(string name) { return this; }
        public void SetValue(string name, object value) { }
        public void SetValue(string name, object value, RegistryValueKind kind) { }
        public void DeleteSubKeyTree(string name, bool throwOnMissing) { }
        public void Dispose() { }
    }

    internal static class Registry
    {
        public static readonly RegistryKey CurrentUser = new RegistryKey();
    }
}
