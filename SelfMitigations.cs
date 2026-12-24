using System;
using System.Runtime.InteropServices;

namespace Ceprkac
{
    /// <summary>
    /// Self-applied process mitigations, set at startup before any third-party
    /// module maps. InjectedModuleCleaner unloads foreign modules after they load;
    /// these policies close two injection classes before they happen:
    ///
    ///  - ExtensionPointDisable: legacy extensibility mechanisms (AppInit DLLs and
    ///    friends) never load into this process.
    ///  - PreferSystem32Images: a module name that also exists in System32 always
    ///    resolves to the System32 copy, so a plant dropped next to Ceprkac.exe
    ///    never wins the search order.
    ///
    /// webview2loader.dll is not a System32 name and .NET Framework assemblies load
    /// from the GAC, so normal operation is unaffected. WebView2 child processes are
    /// separate executables and are not covered; they get Microsoft's own mitigations.
    /// Once set, mitigations cannot be relaxed for the lifetime of the process.
    /// </summary>
    internal static class SelfMitigations
    {
        // PROCESS_MITIGATION_POLICY enum values (winnt.h).
        private const int ProcessExtensionPointDisablePolicy = 6;
        private const int ProcessImageLoadPolicy = 10;

        // PROCESS_MITIGATION_EXTENSION_POINT_DISABLE_POLICY.Flags
        private const uint ExtensionPointDisable = 1;
        // PROCESS_MITIGATION_IMAGE_LOAD_POLICY.Flags
        private const uint PreferSystem32Images = 1;

        public static void Apply()
        {
            try { Set(ProcessExtensionPointDisablePolicy, ExtensionPointDisable); } catch { }
            try { Set(ProcessImageLoadPolicy, PreferSystem32Images); } catch { }
        }

        private static void Set(int policy, uint flags)
        {
            uint value = flags;
            SetProcessMitigationPolicy(policy, ref value, (UIntPtr)sizeof(uint));
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessMitigationPolicy(int policy, ref uint lpBuffer, UIntPtr dwLength);
    }
}
