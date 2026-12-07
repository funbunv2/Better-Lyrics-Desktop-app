using System.Runtime.InteropServices;
using System.Text;

namespace Composer.Updater;

// Windows Installer sends progress records even when its built-in UI is disabled.
internal sealed class InstallerProgress
{
    private long total, position, actionTicks;
    private bool backwards, scripting;
    public double? Percentage { get; private set; }

    public void Reset() { total = position = actionTicks = 0; backwards = scripting = false; Percentage = null; }

    public void Receive(uint message, uint record)
    {
        switch (message & 0xff000000)
        {
            case 0x08000000: actionTicks = 0; break;
            case 0x09000000: Advance(actionTicks); break;
            case 0x0a000000:
                var type = MsiRecordGetInteger(record, 1);
                var ticks = Math.Max(0, MsiRecordGetInteger(record, 2));
                switch (type)
                {
                    case 0:
                        total = ticks;
                        backwards = MsiRecordGetInteger(record, 3) == 1;
                        scripting = MsiRecordGetInteger(record, 4) == 1;
                        position = backwards ? total : 0;
                        actionTicks = 0;
                        break;
                    case 1: actionTicks = MsiRecordGetInteger(record, 3) == 1 ? ticks : 0; break;
                    case 2: Advance(ticks); break;
                    case 3: total += ticks; if (backwards) position += ticks; break;
                }
                break;
        }
        Percentage = total > 0 && !scripting && !backwards ? Math.Clamp(100.0 * position / total, 0, 99) : null;
    }

    private void Advance(long ticks) { if (total > 0) position = Math.Clamp(position + (backwards ? -ticks : ticks), 0, total); }

    [DllImport("msi.dll", ExactSpelling = true)]
    private static extern int MsiRecordGetInteger(uint record, uint field);
}

internal static class WindowsInstaller
{
    private const string ComposerUpgradeCode = "{6EFE006B-BDBE-4C23-A9B0-AD40ABF75658}";
    private const int ProductInstalled = 5;
    private const int ProductAbsent = 2;
    private const uint NoMoreProducts = 259;
    private const string OperationProperties = "REBOOT=ReallySuppress MSIRESTARTMANAGERCONTROL=Disable";

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int RecordHandler(IntPtr context, uint type, uint record);

    [DllImport("msi.dll", ExactSpelling = true)]
    private static extern uint MsiSetExternalUIRecord(RecordHandler? handler, uint filter, IntPtr context, out IntPtr previous);

    [DllImport("msi.dll", ExactSpelling = true)]
    private static extern uint MsiSetInternalUI(uint level, IntPtr owner);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiInstallProductW(string package, string properties);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiEnumRelatedProductsW(string upgradeCode, uint reserved, uint index, StringBuilder product);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MsiQueryProductStateW(string product);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiConfigureProductExW(string product, int level, int state, string properties);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiEnableLogW(uint mode, string path, uint attributes);

    public static uint Install(string package, string directory, string log, Action<double?> report, bool? desktopShortcut = null)
    {
        var properties = OperationProperties + " INSTALLFOLDER=\"" + directory.TrimEnd('\\') + "\"";
        if (desktopShortcut is bool shortcut)
            properties += shortcut ? " ADDLOCAL=Composer,DesktopShortcut" : " ADDLOCAL=Composer";
        return Run(log, report, () => MsiInstallProductW(package, properties));
    }

    public static uint Maintain(bool remove, string log, Action<double?> report)
    {
        var product = FindInstalledProduct();
        return Run(log, report, () => MsiConfigureProductExW(product, 0, remove ? ProductAbsent : ProductInstalled,
            remove ? OperationProperties : OperationProperties + " REINSTALL=ALL REINSTALLMODE=omus"));
    }

    private static string FindInstalledProduct()
    {
        string? installed = null;
        var productCode = new StringBuilder(39);
        for (uint index = 0; ; index++)
        {
            productCode.Clear();
            var result = MsiEnumRelatedProductsW(ComposerUpgradeCode, 0, index, productCode);
            if (result == NoMoreProducts) break;
            if (result != 0) throw new InvalidOperationException($"Windows Installer couldn't find Composer (error {result}).");
            var candidate = productCode.ToString();
            if (MsiQueryProductStateW(candidate) != ProductInstalled) continue;
            if (installed is not null) throw new InvalidOperationException("Multiple Composer installations were found. Choose the intended one in Windows Installed apps.");
            installed = candidate;
        }
        return installed ?? throw new InvalidOperationException("Windows Installer couldn't find a Composer installation for this account.");
    }

    private static uint Run(string log, Action<double?> report, Func<uint> execute)
    {
        var progress = new InstallerProgress();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        RecordHandler handler = (_, type, record) =>
        {
            try
            {
                progress.Receive(type, record);
                if (clock.ElapsedMilliseconds >= 80)
                {
                    report(progress.Percentage);
                    clock.Restart();
                }
            }
            catch { /* Never let a managed exception cross the installer callback. */ }
            return 1; // IDOK for the progress/action records requested below.
        };
        var oldLevel = MsiSetInternalUI(2 | 0x100, IntPtr.Zero); // NONE + UACONLY
        try
        {
            MsiEnableLogW(0x3fff, log, 0);
            var registered = MsiSetExternalUIRecord(handler, 0x100 | 0x200 | 0x400, IntPtr.Zero, out _);
            if (registered != 0) return registered;
            try { return execute(); }
            finally { MsiSetExternalUIRecord(null, 0, IntPtr.Zero, out _); GC.KeepAlive(handler); }
        }
        finally { MsiSetInternalUI(oldLevel, IntPtr.Zero); }
    }
}
