using System.Runtime.InteropServices;
using System.Text;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.Platform.Windows;

/// <summary>
/// Voice API keys in the Windows Credential Manager: generic credentials, target <c>MindWheel/voice-api/&lt;provider&gt;</c>,
/// the value UTF-8, user name <c>MindWheel</c>, <c>CRED_PERSIST_LOCAL_MACHINE</c> (engine-host.md, Secrets). The engine
/// reads it with <c>CredReadW</c> under the same target.
/// </summary>
public sealed class CredentialSecretStore : ISecretStore
{
    private const int CredTypeGeneric = 1;
    private const int CredPersistLocalMachine = 2;

    public void Write(string name, string secret)
    {
        var blob = Encoding.UTF8.GetBytes(secret);
        var handle = GCHandle.Alloc(blob, GCHandleType.Pinned);
        try
        {
            var cred = new CREDENTIAL
            {
                Type = CredTypeGeneric,
                TargetName = name,
                CredentialBlobSize = blob.Length,
                CredentialBlob = handle.AddrOfPinnedObject(),
                Persist = CredPersistLocalMachine,
                UserName = "MindWheel",
            };
            if (!CredWrite(ref cred, 0)) throw new InvalidOperationException($"Couldn't save the key in Credential Manager (error {Marshal.GetLastWin32Error()}).");
        }
        finally
        {
            Array.Clear(blob);
            handle.Free();
        }
    }

    public bool Exists(string name)
    {
        if (!CredRead(name, CredTypeGeneric, 0, out var ptr)) return false;
        CredFree(ptr);
        return true;
    }

    public void Delete(string name) => CredDelete(name, CredTypeGeneric, 0);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref CREDENTIAL credential, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}
