using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace HyFib.HealthCare360.WindowsInterop;

/// <summary>What Windows knows of a file in a folder a cloud app, such as OneDrive, keeps in step with the cloud.</summary>
public enum CloudFileState
{
    /// <summary>There is no such file.</summary>
    NotThere,

    /// <summary>An ordinary file: the cloud app has not taken it up yet, or no cloud app looks after its folder.</summary>
    NotTakenUp,

    /// <summary>The cloud app looks after it, and has not said that the cloud holds it as it is here.</summary>
    Pending,

    /// <summary>The cloud app has marked it in sync: the cloud holds it as it is here. A change to the file takes the mark away.</summary>
    InSync,
}

/// <summary>
/// What Windows' Cloud Files (cldapi.dll, the part of Windows that OneDrive's Files On-Demand is built on) says of a file:
/// whether the cloud app that looks after its folder has marked it in sync. It is the mark behind the green tick in File
/// Explorer. Any account that may see the file's attributes may ask, a Windows service too, and asking neither changes the
/// file nor downloads it. Windows 10 version 1709 and later; elsewhere no file is looked after by a cloud app.
/// </summary>
public static class CloudFiles
{
    private const int Ok = 0;

    /// <summary>HRESULT_FROM_WIN32(ERROR_MORE_DATA): the buffer holds the part asked for, and not the app's own data after it.</summary>
    private const int MoreData = unchecked((int)0x800700EA);

    private const int FileNotFound = 2;
    private const int PathNotFound = 3;

    private const uint ReadAttributes = 0x80;
    private const uint ShareAll = 0x7;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;

    /// <summary>CF_PLACEHOLDER_INFO_BASIC: the pin state (4 bytes), the in-sync state (4 bytes), then ids and the app's own data.</summary>
    private const int BasicInfo = 0;

    private const int InSyncOffset = 4;
    private const int InSync = 1;

    /// <summary>Whether a cloud app on this computer looks after the folder or file at <paramref name="path"/>, a full path.</summary>
    public static bool IsLookedAfter(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            var info = new byte[8];
            return CfGetSyncRootInfoByPath(path, BasicInfo, info, (uint)info.Length, out _) is Ok or MoreData;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>What Windows knows of the file at <paramref name="path"/>. <see cref="IOException"/> when it may not be looked at.</summary>
    public static CloudFileState StateOf(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!OperatingSystem.IsWindows())
        {
            return File.Exists(path) ? CloudFileState.NotTakenUp : CloudFileState.NotThere;
        }

        using var file = CreateFileW(path, ReadAttributes, ShareAll, IntPtr.Zero, OpenExisting, BackupSemantics, IntPtr.Zero);
        if (file.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            return (error is FileNotFound or PathNotFound)
                ? CloudFileState.NotThere
                : throw new IOException($"{path} could not be looked at: {new Win32Exception(error).Message}");
        }

        try
        {
            // Room for the pin and in-sync states, the ids, and the app's own data, which Windows keeps to 4 KB.
            var info = new byte[8192];
            if (CfGetPlaceholderInfo(file, BasicInfo, info, (uint)info.Length, out _) is not (Ok or MoreData))
            {
                return CloudFileState.NotTakenUp;
            }

            return BitConverter.ToInt32(info, InSyncOffset) == InSync ? CloudFileState.InSync : CloudFileState.Pending;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return CloudFileState.NotTakenUp;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("cldapi.dll")]
    private static extern int CfGetPlaceholderInfo(SafeFileHandle file, int infoClass, [Out] byte[] info, uint infoLength, out uint returnedLength);

    [DllImport("cldapi.dll", CharSet = CharSet.Unicode)]
    private static extern int CfGetSyncRootInfoByPath(string path, int infoClass, [Out] byte[] info, uint infoLength, out uint returnedLength);
}
