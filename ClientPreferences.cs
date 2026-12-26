using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VeltrixClient;

internal enum PingMode { Tcp, Icmp, Vless }

internal sealed record ClientPreferences(PingMode Ping, string[] DirectDomains, string[] DirectIps)
{
    private static readonly string FileName = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VeltrixClient", "preferences.bin");
    private static ClientPreferences current = Read();
    internal static ClientPreferences Current => Volatile.Read(ref current);
    internal string PingLabel => Ping switch
    {
        PingMode.Icmp => "ICMP · ответ узла",
        PingMode.Vless => "VLESS · HTTPS через профиль",
        _ => "TCP · соединение с портом"
    };

    private static ClientPreferences Read()
    {
        try
        {
            if (File.Exists(FileName))
            {
                var json = ProtectedData.Unprotect(File.ReadAllBytes(FileName), null, DataProtectionScope.CurrentUser);
                var settings = JsonSerializer.Deserialize<ClientPreferences>(json) ?? throw new FormatException();
                if (!Enum.IsDefined(settings.Ping)) throw new FormatException();
                Validate(settings.DirectDomains, settings.DirectIps);
                return settings;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException or FormatException)
        {
            ClientLog.Write("Не удалось прочитать настройки. Используются правила по умолчанию.");
        }
        return new(PingMode.Tcp, [], []);
    }

    internal void Save()
    {
        Validate(DirectDomains, DirectIps);
        Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        byte[] content = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(this), null, DataProtectionScope.CurrentUser);
        var temp = FileName + ".tmp";
        File.WriteAllBytes(temp, content);
        File.Move(temp, FileName, true);
        Volatile.Write(ref current, this);
    }

    internal static void Validate(string[] domains, string[] ips)
    {
        if (domains == null || ips == null || domains.Length + ips.Length > 512 ||
            domains.Concat(ips).Any(x => string.IsNullOrEmpty(x) || x.Length > 253) ||
            domains.Concat(ips).Sum(x => x.Length + 1) > 32768)
            throw new FormatException("Список ограничен 512 записями и 32 КБ.");
        if (domains.Any(x => Domain(x) != x) || ips.Any(x => Address(x) != x))
            throw new FormatException("Проверьте формат доменов и IP.");
    }

    internal ClientPreferences WithBypass(string input)
    {
        var domains = new HashSet<string>();
        var ips = new HashSet<string>();
        int line = 0;
        foreach (var raw in input.Split('\n', StringSplitOptions.TrimEntries))
        {
            line++;
            if (raw.Length == 0) continue;
            if (Address(raw) is { } ip) ips.Add(ip);
            else if (Domain(raw) is { } domain) domains.Add(domain);
            else throw new FormatException($"Строка {line}. Укажите домен без пути и порта, IP или сеть CIDR.");
        }
        var result = this with { DirectDomains = [.. domains.Order(StringComparer.Ordinal)], DirectIps = [.. ips.Order(StringComparer.Ordinal)] };
        Validate(result.DirectDomains, result.DirectIps);
        return result;
    }

    private static string? Domain(string raw)
    {
        var value = raw.StartsWith("*.", StringComparison.Ordinal) ? raw[2..] : raw;
        if (value.EndsWith('.')) value = value[..^1];
        if (value.Length is 0 or > 253) return null;
        try
        {
            var ascii = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(value).ToLowerInvariant();
            if (ascii.Length > 253 || ascii.EndsWith('.') || !ascii.Contains('.') ||
                ascii.Split('.')[^1].All(char.IsDigit) || IPAddress.TryParse(ascii, out _)) return null;
            return ascii;
        }
        catch (ArgumentException) { return null; }
    }

    private static string? Address(string raw)
    {
        var parts = raw.Split('/', 2);
        if (parts[0].IndexOfAny(['%', '[', ']']) >= 0 ||
            !IPAddress.TryParse(parts[0], out var ip) || !parts[0].Contains(':') && parts[0] != ip.ToString()) return null;
        if (parts.Length == 1) return ip.ToString();
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var prefix) ||
            prefix > ip.GetAddressBytes().Length * 8) return null;
        return new System.Net.IPNetwork(ip, prefix).ToString();
    }
}

internal static class ClientLog
{
    // Only application status messages. Do not retain raw Xray output or exception text.
    private static readonly Queue<string> Entries = new();
    internal static void Write(string message)
    {
        var safe = Regex.Replace(message, @"(?i)\S+://\S*|(?:token|secret|password|uuid|pbk|sid)\s*[:=]\s*\S+|[a-z0-9_+-]{24,}", "[скрыто]");
        safe = safe.ReplaceLineEndings(" ");
        lock (Entries)
        {
            if (Entries.Count == 500) Entries.Dequeue();
            Entries.Enqueue($"{DateTime.Now:HH:mm:ss}  {safe}");
        }
    }

    internal static string Snapshot() { lock (Entries) return string.Join(Environment.NewLine, Entries); }
    internal static void Clear() { lock (Entries) Entries.Clear(); }
}
