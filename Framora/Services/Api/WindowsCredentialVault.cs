using System.Runtime.InteropServices;

namespace Framora.Services.Api;

internal sealed class WindowsCredentialVault : IKeyVault
{
    private const uint Generic = 1;
    private const uint LocalMachine = 2;
    private const int NotFound = 1168;
    public string Description => "保存在此电脑的 Windows 凭据管理器中";
    private static string Target(string account) => "Framora/API/" + account;
    private static Exception Failure() => new InvalidOperationException("无法访问 Windows 凭据管理器，请检查当前登录会话。");

    public string? Read(string account)
    {
        if (!CredReadW(Target(account), Generic, 0, out var pointer))
        {
            if (Marshal.GetLastWin32Error() == NotFound) return null;
            throw Failure();
        }
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            return Marshal.PtrToStringUTF8(credential.Blob, checked((int)credential.BlobSize));
        }
        finally { CredFree(pointer); }
    }

    public void Add(string account, string key)
    {
        var credential = new Credential
        {
            Type = Generic, TargetName = Target(account), UserName = "Framora", Persist = LocalMachine,
            BlobSize = (uint)System.Text.Encoding.UTF8.GetByteCount(key), Blob = Marshal.StringToCoTaskMemUTF8(key)
        };
        try { if (!CredWriteW(ref credential, 0)) throw Failure(); }
        finally { Marshal.ZeroFreeCoTaskMemUTF8(credential.Blob); }
    }

    public void Delete(string account)
    {
        if (!CredDeleteW(Target(account), Generic, 0) && Marshal.GetLastWin32Error() != NotFound) throw Failure();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags, Type;
        public string TargetName;
        public nint Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint BlobSize;
        public nint Blob;
        public uint Persist, AttributeCount;
        public nint Attributes, TargetAlias;
        public string UserName;
    }

    [DllImport("Advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CredReadW(string target, uint type, uint flags, out nint pointer);
    [DllImport("Advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CredWriteW(ref Credential data, uint flags);
    [DllImport("Advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CredDeleteW(string target, uint type, uint flags);
    [DllImport("Advapi32.dll")] private static extern void CredFree(nint pointer);
}
