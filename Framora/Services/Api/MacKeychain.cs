using System.Runtime.InteropServices;
using System.Text;

namespace Framora.Services.Api;

/// <summary>直接调用 Security.framework，密钥不经过命令行、环境变量或临时文件。</summary>
internal sealed class MacKeychain : IKeyVault
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const string Core = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const int NotFound = -25300;
    private static readonly nint Sec = NativeLibrary.Load(Security);
    private static readonly nint Cf = NativeLibrary.Load(Core);
    public string Description => "保存在此 Mac 的钥匙串中";
    private static nint Constant(nint library, string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(library, name));

    private static void Check(int status)
    {
        if (status != 0)
            throw new InvalidOperationException($"无法访问 macOS 钥匙串（{status}），请检查钥匙串权限。");
    }

    public string? Read(string account)
    {
        using var query = new Query(account);
        query.Set("kSecReturnData", Constant(Cf, "kCFBooleanTrue"));
        var status = SecItemCopyMatching(query.Handle, out var data);
        if (status == NotFound) return null;
        Check(status);
        try
        {
            int length = checked((int)CFDataGetLength(data));
            return Marshal.PtrToStringUTF8(CFDataGetBytePtr(data), length);
        }
        finally { CFRelease(data); }
    }

    public void Add(string account, string key)
    {
        using var query = new Query(account);
        var bytes = Encoding.UTF8.GetBytes(key);
        try
        {
            query.SetCreated("kSecValueData", CFDataCreate(0, bytes, bytes.Length));
            Check(SecItemAdd(query.Handle, 0));
        }
        finally { Array.Clear(bytes); }
    }

    public void Delete(string account)
    {
        using var query = new Query(account);
        var status = SecItemDelete(query.Handle);
        if (status != NotFound) Check(status);
    }

    private sealed class Query : IDisposable
    {
        public nint Handle { get; } = CFDictionaryCreateMutable(0, 0, NativeLibrary.GetExport(Cf, "kCFTypeDictionaryKeyCallBacks"),
            NativeLibrary.GetExport(Cf, "kCFTypeDictionaryValueCallBacks"));

        public Query(string account)
        {
            try
            {
                Set("kSecClass", Constant(Sec, "kSecClassGenericPassword"));
                SetCreated("kSecAttrService", CFStringCreateWithCString(0, "io.github.orchidhollow.framora.api", 0x08000100));
                SetCreated("kSecAttrAccount", CFStringCreateWithCString(0, account, 0x08000100));
            }
            catch { Dispose(); throw; }
        }

        public void Set(string key, nint value) => CFDictionarySetValue(Handle, Constant(Sec, key), value);
        public void SetCreated(string key, nint value)
        {
            try { Set(key, value); } // 字典的 CFType 回调持有一份引用。
            finally { CFRelease(value); }
        }
        public void Dispose() => CFRelease(Handle);
    }

    [DllImport(Security)] private static extern int SecItemAdd(nint attributes, nint result);
    [DllImport(Security)] private static extern int SecItemDelete(nint query);
    [DllImport(Security)] private static extern int SecItemCopyMatching(nint query, out nint data);
    [DllImport(Core)] private static extern nint CFDictionaryCreateMutable(nint allocator, nint capacity, nint keys, nint values);
    [DllImport(Core)] private static extern void CFDictionarySetValue(nint dictionary, nint key, nint value);
    [DllImport(Core)] private static extern nint CFStringCreateWithCString(nint allocator,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string value, uint encoding);
    [DllImport(Core)] private static extern nint CFDataCreate(nint allocator, byte[] data, nint length);
    [DllImport(Core)] private static extern nint CFDataGetBytePtr(nint data);
    [DllImport(Core)] private static extern nint CFDataGetLength(nint data);
    [DllImport(Core)] private static extern void CFRelease(nint value);
}
