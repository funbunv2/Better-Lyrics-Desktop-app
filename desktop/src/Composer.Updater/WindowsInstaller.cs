using System.Runtime.InteropServices;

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
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int RecordHandler(IntPtr context, uint type, uint record);

    [DllImport("msi.dll", ExactSpelling = true)]
    private static extern uint MsiSetExternalUIRecord(RecordHandler? handler, uint filter, IntPtr context, out IntPtr previous);

    [DllImport("msi.dll", ExactSpelling = true)]
    private static extern uint MsiSetInternalUI(uint level, IntPtr owner);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiInstallProductW(string package, string properties);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiEnableLogW(uint mode, string path, uint attributes);

    public static uint Install(string package, string directory, string log, Action<double?> report, bool? desktopShortcut = null)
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
            try
            {
                var properties = "REBOOT=ReallySuppress MSIRESTARTMANAGERCONTROL=Disable INSTALLFOLDER=\"" + directory.TrimEnd('\\') + "\"";
                if (desktopShortcut is bool shortcut)
                    properties += shortcut ? " ADDLOCAL=Composer,DesktopShortcut" : " ADDLOCAL=Composer";
                return MsiInstallProductW(package, properties);
            }
            finally { MsiSetExternalUIRecord(null, 0, IntPtr.Zero, out _); GC.KeepAlive(handler); }
        }
        finally { MsiSetInternalUI(oldLevel, IntPtr.Zero); }
    }
}
