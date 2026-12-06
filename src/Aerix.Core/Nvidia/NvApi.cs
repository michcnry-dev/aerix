using System.Runtime.InteropServices;
using Aerix.Core.Logging;

namespace Aerix.Core.Nvidia;

/// <summary>Where a driver setting's current value comes from.</summary>
public enum NvSettingSource
{
    /// <summary>Set explicitly in this profile (by the user, NVIDIA Control Panel or AERIX).</summary>
    Profile,
    /// <summary>NVIDIA's own predefined value for this profile (e.g. a game profile NVIDIA ships).</summary>
    Predefined,
    /// <summary>Not set in this profile: inherited from the global profile.</summary>
    Inherited,
    /// <summary>Not set anywhere: the driver's built-in default applies (Value is meaningless).</summary>
    DriverDefault,
}

public sealed record NvSettingValue(uint Value, NvSettingSource Source);

public sealed class NvApiException : Exception
{
    public NvApiException(string function, int status)
        : base($"{function} failed: {Describe(status)}") => Status = status;

    public int Status { get; }

    public static string Describe(int status) => status switch
    {
        NvApi.InvalidUserPrivilege => "administrator rights are needed to change NVIDIA settings",
        NvApi.NvidiaDeviceNotFound => "no NVIDIA graphics card was found",
        NvApi.ApiNotInitialized => "the NVIDIA driver interface could not be started",
        NvApi.IncompatibleStructVersion => "this NVIDIA driver uses a newer settings format AERIX doesn't support",
        _ => $"NVIDIA driver error {status}",
    };
}

/// <summary>
/// Minimal wrapper over NVIDIA's public NVAPI driver-settings (DRS) interface, the same interface NVIDIA Control
/// Panel uses. Function and setting ids come from NVIDIA's public SDK (github.com/NVIDIA/nvapi:
/// nvapi_interface.h, NvApiDriverSettings.h). Only DWORD settings are read or written. Every struct carries a
/// version number that the driver checks, so a layout mismatch is refused by the driver instead of misread.
/// </summary>
public static class NvApi
{
    // NvAPI_Status (nvapi_lite_common.h)
    public const int Ok = 0;
    public const int ApiNotInitialized = -4;
    public const int NvidiaDeviceNotFound = -6;
    public const int IncompatibleStructVersion = -9;
    public const int InvalidUserPrivilege = -137;
    public const int SettingNotFound = -160;
    public const int ProfileNotFound = -163;
    public const int ExecutableNotFound = -166;

    // Function ids (nvapi_interface.h)
    private const uint IdInitialize = 0x0150e828;
    private const uint IdCreateSession = 0x0694d52e;
    private const uint IdDestroySession = 0xdad9cff8;
    private const uint IdLoadSettings = 0x375dbd6b;
    private const uint IdSaveSettings = 0xfcbc7e14;
    private const uint IdGetCurrentGlobalProfile = 0x617bff9f;
    private const uint IdGetSetting = 0x73bf8338;
    private const uint IdSetSetting = 0x577dd202;
    private const uint IdDeleteProfileSetting = 0xe4a26362;
    private const uint IdFindApplicationByName = 0xeee566b2;

    // NVDRS_SETTING_V1 layout: version, settingName (NvAPI_UnicodeString = 2048 UTF-16 chars), settingId,
    // settingType, settingLocation, isCurrentPredefined, isPredefinedValid, then two value unions.
    private const int UnicodeBytes = 2048 * 2;
    private const int OffName = 4;
    private const int OffId = OffName + UnicodeBytes;      // 4100
    private const int OffType = OffId + 4;
    private const int OffLocation = OffType + 4;
    private const int OffIsCurrentPredefined = OffLocation + 4;
    private const int OffIsPredefinedValid = OffIsCurrentPredefined + 4;
    private const int OffPredefined = OffIsPredefinedValid + 4; // 4120

    /// <summary>
    /// The value unions hold a 4100-byte binary setting and, in newer SDKs, a 64-bit value (which pads each
    /// union to 4104 bytes). Both sizes are tried; the driver rejects the wrong one with IncompatibleStructVersion.
    /// </summary>
    private static readonly int[] UnionSizeCandidates = { 4104, 4100 };
    private static int? _unionSize;

    // NVDRS_APPLICATION_V4: version, isPredefined, appName, userFriendlyName, launcher, fileInFolder, flags, commandLine.
    private const int ApplicationSize = 4 + 4 + UnicodeBytes * 4 + 4 + UnicodeBytes;
    private const uint ApplicationVersion = ApplicationSize | (4u << 16);

    private const uint DwordType = 0;
    private const int CurrentProfileLocation = 0;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int InitializeFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SessionOutFn(out IntPtr session);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SessionFn(IntPtr session);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ProfileOutFn(IntPtr session, out IntPtr profile);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetSettingFn(IntPtr session, IntPtr profile, uint id, IntPtr setting);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SetSettingFn(IntPtr session, IntPtr profile, IntPtr setting);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DeleteSettingFn(IntPtr session, IntPtr profile, uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FindAppFn(IntPtr session, IntPtr appName, out IntPtr profile, IntPtr application);

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr QueryInterface(uint id);

    private static readonly object Gate = new();
    private static bool? _available;

    /// <summary>True when an NVIDIA driver with NVAPI is installed and a GPU was found.</summary>
    public static bool IsAvailable
    {
        get
        {
            lock (Gate)
            {
                if (_available != null) return _available.Value;
                try
                {
                    _available = Fn<InitializeFn>(IdInitialize)() == Ok;
                }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
                {
                    _available = false;
                }
                catch (Exception ex)
                {
                    Log.Warning("NVAPI could not be loaded.", ex);
                    _available = false;
                }
                return _available.Value;
            }
        }
    }

    /// <summary>Reads a DWORD setting. Null when the profile doesn't exist (game not known to the driver).</summary>
    public static NvSettingValue? Read(string? appExe, uint settingId) =>
        WithSession(appExe, save: false, (session, profile) => ReadIn(session, profile, settingId));

    /// <summary>Sets a DWORD setting in the profile and saves.</summary>
    public static void Write(string? appExe, uint settingId, uint value) =>
        WithSession(appExe, save: true, (session, profile) =>
        {
            // The driver checks the struct version before it changes anything, so when the size isn't known yet
            // (e.g. every read so far was "not found"), a wrong candidate is simply refused.
            foreach (var union in _unionSize is { } known ? new[] { known } : UnionSizeCandidates)
            {
                var size = OffPredefined + union * 2;
                var buffer = Marshal.AllocHGlobal(size);
                try
                {
                    Zero(buffer, size);
                    Marshal.WriteInt32(buffer, 0, (int)SettingVersion(size));
                    Marshal.WriteInt32(buffer, OffId, (int)settingId);
                    Marshal.WriteInt32(buffer, OffType, (int)DwordType);
                    Marshal.WriteInt32(buffer, OffPredefined + union, (int)value); // u32CurrentValue
                    var status = Fn<SetSettingFn>(IdSetSetting)(session, profile, buffer);
                    if (status == IncompatibleStructVersion && _unionSize == null) continue;
                    Check("NvAPI_DRS_SetSetting", status);
                    if (_unionSize == null)
                    {
                        _unionSize = union;
                        Log.Info($"NVAPI settings struct: {size} bytes.");
                    }
                    return true;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            throw new NvApiException("NvAPI_DRS_SetSetting", IncompatibleStructVersion);
        });

    /// <summary>Removes the profile's own value so the predefined/inherited/driver default applies again.</summary>
    public static void Reset(string? appExe, uint settingId) =>
        WithSession(appExe, save: true, (session, profile) =>
        {
            var status = Fn<DeleteSettingFn>(IdDeleteProfileSetting)(session, profile, settingId);
            if (status != SettingNotFound) Check("NvAPI_DRS_DeleteProfileSetting", status);
            return true;
        });

    /// <summary>True when the driver has a profile for this executable (e.g. "RobloxPlayerBeta.exe").</summary>
    public static bool HasProfile(string appExe) =>
        WithSession(appExe, save: false, (_, _) => true) is true;

    // ------------------------------------------------------------------ plumbing

    private static T? WithSession<T>(string? appExe, bool save, Func<IntPtr, IntPtr, T> action)
    {
        lock (Gate)
        {
            if (!IsAvailable) throw new NvApiException("NvAPI_Initialize", NvidiaDeviceNotFound);
            Check("NvAPI_DRS_CreateSession", Fn<SessionOutFn>(IdCreateSession)(out var session));
            try
            {
                Check("NvAPI_DRS_LoadSettings", Fn<SessionFn>(IdLoadSettings)(session));
                IntPtr profile;
                if (appExe == null)
                {
                    Check("NvAPI_DRS_GetCurrentGlobalProfile", Fn<ProfileOutFn>(IdGetCurrentGlobalProfile)(session, out profile));
                }
                else
                {
                    profile = FindApplicationProfile(session, appExe);
                    if (profile == IntPtr.Zero) return default;
                }

                var result = action(session, profile);
                if (save) Check("NvAPI_DRS_SaveSettings", Fn<SessionFn>(IdSaveSettings)(session));
                return result;
            }
            finally
            {
                Fn<SessionFn>(IdDestroySession)(session);
            }
        }
    }

    private static IntPtr FindApplicationProfile(IntPtr session, string appExe)
    {
        var name = Marshal.AllocHGlobal(UnicodeBytes);
        var app = Marshal.AllocHGlobal(ApplicationSize);
        try
        {
            Zero(name, UnicodeBytes);
            var chars = appExe.ToCharArray(0, Math.Min(appExe.Length, 2047));
            Marshal.Copy(chars, 0, name, chars.Length);
            Zero(app, ApplicationSize);
            Marshal.WriteInt32(app, 0, (int)ApplicationVersion);
            var status = Fn<FindAppFn>(IdFindApplicationByName)(session, name, out var profile, app);
            if (status is ExecutableNotFound or ProfileNotFound) return IntPtr.Zero;
            Check("NvAPI_DRS_FindApplicationByName", status);
            return profile;
        }
        finally
        {
            Marshal.FreeHGlobal(name);
            Marshal.FreeHGlobal(app);
        }
    }

    private static NvSettingValue ReadIn(IntPtr session, IntPtr profile, uint settingId)
    {
        foreach (var union in _unionSize is { } known ? new[] { known } : UnionSizeCandidates)
        {
            var size = OffPredefined + union * 2;
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                Zero(buffer, size);
                Marshal.WriteInt32(buffer, 0, (int)SettingVersion(size));
                var status = Fn<GetSettingFn>(IdGetSetting)(session, profile, settingId, buffer);
                if (status == IncompatibleStructVersion && _unionSize == null) continue;
                // Not present anywhere: the driver default applies. (Says nothing about the struct size.)
                if (status == SettingNotFound) return new NvSettingValue(0, NvSettingSource.DriverDefault);
                Check("NvAPI_DRS_GetSetting", status);
                if (_unionSize == null)
                {
                    _unionSize = union;
                    Log.Info($"NVAPI settings struct: {size} bytes.");
                }

                var location = Marshal.ReadInt32(buffer, OffLocation);
                var isPredefined = Marshal.ReadInt32(buffer, OffIsCurrentPredefined) != 0;
                var value = (uint)Marshal.ReadInt32(buffer, OffPredefined + union);
                var source = location != CurrentProfileLocation ? NvSettingSource.Inherited
                    : isPredefined ? NvSettingSource.Predefined
                    : NvSettingSource.Profile;
                return new NvSettingValue(value, source);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        throw new NvApiException("NvAPI_DRS_GetSetting", IncompatibleStructVersion);
    }

    private static uint SettingVersion(int size) => (uint)size | (1u << 16);

    private static T Fn<T>(uint id) where T : Delegate
    {
        var ptr = QueryInterface(id);
        if (ptr == IntPtr.Zero) throw new EntryPointNotFoundException($"NVAPI function 0x{id:x8} is not available in this driver.");
        return Marshal.GetDelegateForFunctionPointer<T>(ptr);
    }

    private static void Check(string function, int status)
    {
        if (status != Ok) throw new NvApiException(function, status);
    }

    private static void Zero(IntPtr ptr, int size) => Marshal.Copy(new byte[size], 0, ptr, size);

    /// <summary>The detected NVDRS_SETTING size in bytes, or null before the first successful read.</summary>
    public static int? DetectedSettingSize => _unionSize is { } u ? OffPredefined + u * 2 : null;
}
