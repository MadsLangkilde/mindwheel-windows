using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MindWheel.Client.Structure;

namespace MindWheel.Platform.Windows;

/// <summary>
/// The PC's side of updating MindWheel (<see cref="AppUpdater"/>): whether this copy was installed by its setup file
/// and can write to its folder, the setup file's Authenticode signature against the running MindWheel's, starting
/// the setup file silently, and quitting so it can replace the files.
/// </summary>
public sealed class WindowsUpdateHost(Func<Task> quit, string? appFolder = null) : IUpdateHost
{
    private readonly string _folder = appFolder ?? AppContext.BaseDirectory;

    public string UpdatesFolder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MindWheel", "Updates");

    public string? CannotUpdate()
    {
        // The setup file leaves its uninstaller beside MindWheel.exe: without it this is a build, not an installed copy.
        if (!File.Exists(Path.Combine(_folder, "unins000.exe")))
            return "This MindWheel wasn't installed with its setup file (a development build), so it doesn't update itself. Build it again instead.";
        try
        {
            var probe = Path.Combine(_folder, $".update-check-{Environment.ProcessId}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"MindWheel can't write to its folder ({_folder}), so it can't update itself. Run the new setup file yourself.";
        }
        return null;
    }

    public const string SignatureFailed = "The new version's signature doesn't check out, so it wasn't installed.";
    public const string OtherPublisher = "The new version is signed by someone else than this one, so it wasn't installed.";

    /// <summary>
    /// A signed MindWheel only installs a setup file with a valid signature from the same publisher. An unsigned one
    /// (as builds are until MindWheel is code-signed) relies on the checksum from the feed alone.
    /// </summary>
    public string? SignatureProblem(string installer)
    {
        var mine = Signer(Environment.ProcessPath ?? Path.Combine(_folder, "MindWheel.exe"));
        if (mine is null) return null;
        if (!Trusted(installer)) return SignatureFailed;
        return Signer(installer) is { } theirs && theirs == mine ? null : OtherPublisher;
    }

    public void StartInstaller(string installer, IReadOnlyList<string> arguments)
    {
        var psi = new ProcessStartInfo(installer) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(installer) ?? "" };
        foreach (var a in arguments) psi.ArgumentList.Add(a);
        Process.Start(psi);
    }

    public Task QuitForUpdateAsync() => quit();

    /// <summary>The Authenticode signer's subject, or null when the file isn't signed.</summary>
    private static string? Signer(string file)
    {
        try
        {
#pragma warning disable SYSLIB0057
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(file));
#pragma warning restore SYSLIB0057
            return cert.Subject;
        }
        catch (CryptographicException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    // MARK: WinVerifyTrust

    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WinTrustData data);

    private const uint WtdUiNone = 2, WtdRevokeNone = 0, WtdChoiceFile = 1, WtdStateActionVerify = 1, WtdStateActionClose = 2;

    /// <summary>The file's signature is valid and chains to a trusted root (no revocation check: no network needed).</summary>
    private static bool Trusted(string file)
    {
        var path = Marshal.StringToHGlobalUni(file);
        var info = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(new WinTrustFileInfo { cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(), pcwszFilePath = path }, info, false);
            var data = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                dwUIChoice = WtdUiNone,
                fdwRevocationChecks = WtdRevokeNone,
                dwUnionChoice = WtdChoiceFile,
                pFile = info,
                dwStateAction = WtdStateActionVerify,
            };
            var action = GenericVerifyV2;
            var result = WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            data.dwStateAction = WtdStateActionClose;
            WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            return result == 0;
        }
        finally
        {
            Marshal.FreeHGlobal(info);
            Marshal.FreeHGlobal(path);
        }
    }
}
