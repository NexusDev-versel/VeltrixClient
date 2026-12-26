using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace VeltrixClient;

/// <summary>Save and restore the active LAN settings, including PAC and auto-detection.</summary>
internal sealed record WindowsProxy(int Flags, string Server, string Bypass, string Script)
{
    private const int PerConnection = 75, FlagsUi = 10, ConnectionFlags = 1, ProxyServer = 2,
        ProxyBypass = 3, AutoConfigUrl = 4, SettingsChanged = 39, Refresh = 37;
    private static readonly string Backup = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VeltrixClient", "proxy-restore.bin");
    private sealed record Snapshot(WindowsProxy Original, WindowsProxy Applied);

    internal static void Enable(int port)
    {
        Recover();
        var applied = new WindowsProxy(3, $"127.0.0.1:{port}", "localhost;127.*;[::1];<local>", "");
        var snapshot = new Snapshot(Read(), applied);
        Directory.CreateDirectory(Path.GetDirectoryName(Backup)!);
        File.WriteAllBytes(Backup, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(snapshot), null, DataProtectionScope.CurrentUser));
        applied.Apply();
        if (Read().Server != applied.Server) throw new InvalidOperationException();
    }

    internal static void Recover()
    {
        if (!File.Exists(Backup)) return;
        byte[] content = ProtectedData.Unprotect(File.ReadAllBytes(Backup), null, DataProtectionScope.CurrentUser);
        var snapshot = JsonSerializer.Deserialize<Snapshot>(content) ?? throw new InvalidDataException();
        // Another program or the user may have changed these settings since connection.
        if (Read().Server == snapshot.Applied.Server) snapshot.Original.Apply();
        File.Delete(Backup);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OptionList
    {
        public int Size;
        public nint Connection;
        public int Count;
        public int Error;
        public nint Options;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Option(int key, nint value)
    {
        public int Key = key;
        public nint Value = value;
    }

    [DllImport("wininet.dll", SetLastError = true)]
    private static extern bool InternetQueryOptionW(nint handle, int option, ref OptionList list, ref int length);
    [DllImport("wininet.dll", SetLastError = true)]
    private static extern bool InternetSetOptionW(nint handle, int option, ref OptionList list, int length);
    [DllImport("wininet.dll", SetLastError = true)]
    private static extern bool InternetSetOptionW(nint handle, int option, nint buffer, int length);
    [DllImport("kernel32.dll")]
    private static extern nint GlobalFree(nint value);

    internal static WindowsProxy Read() => Access(null);
    private void Apply() => Access(this);

    private static WindowsProxy Access(WindowsProxy? settings)
    {
        if (IntPtr.Size != 8) throw new PlatformNotSupportedException();
        Option[] options =
        [
            new(settings == null ? FlagsUi : ConnectionFlags, settings?.Flags ?? 0),
            new(ProxyServer, Marshal.StringToHGlobalUni(settings?.Server)),
            new(ProxyBypass, Marshal.StringToHGlobalUni(settings?.Bypass)),
            new(AutoConfigUrl, Marshal.StringToHGlobalUni(settings?.Script))
        ];
        var pin = GCHandle.Alloc(options, GCHandleType.Pinned);
        var list = new OptionList { Size = Marshal.SizeOf<OptionList>(), Count = options.Length, Options = pin.AddrOfPinnedObject() };
        try
        {
            if (settings == null)
            {
                int size = list.Size;
                if (!InternetQueryOptionW(0, PerConnection, ref list, ref size)) throw new Win32Exception();
                string Value(int index) => Marshal.PtrToStringUni(options[index].Value) ?? "";
                return new((int)options[0].Value, Value(1), Value(2), Value(3));
            }
            if (!InternetSetOptionW(0, PerConnection, ref list, list.Size)) throw new Win32Exception();
            InternetSetOptionW(0, SettingsChanged, 0, 0);
            InternetSetOptionW(0, Refresh, 0, 0);
            return settings;
        }
        finally
        {
            pin.Free();
            for (int i = 1; i < options.Length; i++)
            {
                if (settings == null) GlobalFree(options[i].Value);
                else Marshal.FreeHGlobal(options[i].Value);
            }
        }
    }
}
