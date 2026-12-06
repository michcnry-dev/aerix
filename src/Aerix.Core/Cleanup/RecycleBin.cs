using System.Runtime.InteropServices;
using Aerix.Core.Logging;

namespace Aerix.Core.Cleanup;

/// <summary>
/// Recycle Bin size and emptying via the documented shell functions SHQueryRecycleBin and
/// SHEmptyRecycleBin. Emptying is permanent, so the UI always asks first.
/// </summary>
public static class RecycleBin
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    private const uint SHERB_NOCONFIRMATION = 0x1;
    private const uint SHERB_NOPROGRESSUI = 0x2;
    private const uint SHERB_NOSOUND = 0x4;

    /// <summary>https://learn.microsoft.com/windows/win32/api/shellapi/nf-shellapi-shqueryrecyclebinw</summary>
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? rootPath, ref SHQUERYRBINFO info);

    /// <summary>https://learn.microsoft.com/windows/win32/api/shellapi/nf-shellapi-shemptyrecyclebinw</summary>
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? rootPath, uint flags);

    /// <summary>Total size and item count across all drives.</summary>
    public static (long Bytes, long Items) Query()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        var hr = SHQueryRecycleBin(null, ref info);
        return hr == 0 ? (info.i64Size, info.i64NumItems) : (0, 0);
    }

    /// <summary>Permanently deletes everything in the Recycle Bin. Call only after the user confirmed.</summary>
    public static bool Empty()
    {
        var hr = SHEmptyRecycleBin(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
        // S_OK, or E_UNEXPECTED (0x8000FFFF) when the bin was already empty.
        var ok = hr == 0 || hr == unchecked((int)0x8000FFFF);
        Log.Info($"Recycle Bin emptied (hr=0x{hr:X8}).");
        return ok;
    }
}
