using System.IO.Ports;
using System.Text.RegularExpressions;

namespace ScopeDesk.Core;

public record ConnectionProfile(string Port, int Baud, Handshake Flow, Parity Parity)
{
    public string Description => $"{Port} · ASRL{Port[3..]}::INSTR · {Baud} · {(Flow == Handshake.RequestToSend ? "RTS/CTS" : "None")} · {Parity}";
    public static string NormalizePort(string value)
    {
        var match = Regex.Match(value.Trim(), @"^(?:COM([1-9]\d*)|ASRL([1-9]\d*)::INSTR)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) throw new ArgumentException("COM3 veya ASRL3::INSTR biçiminde bir port seçin.");
        return "COM" + (match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value);
    }
    public static IEnumerable<ConnectionProfile> Candidates(IEnumerable<string> ports, int preferredBaud, Handshake preferredFlow, Parity parity)
    {
        foreach (string port in ports.Select(NormalizePort).Distinct())
        foreach (int baud in new[] { preferredBaud, 9600, 19200 }.Distinct())
        foreach (var flow in new[] { preferredFlow, preferredFlow == Handshake.None ? Handshake.RequestToSend : Handshake.None })
            yield return new(port, baud, flow, parity);
    }
}

public record ConnectedScope(ScopeSession Session, ConnectionProfile Profile);
public static class ScopeDiscovery
{
    public static ConnectedScope Find(IEnumerable<ConnectionProfile> profiles, Func<ConnectionProfile, IWire> open,
        CancellationToken ct, Action<ConnectionProfile>? progress = null)
    {
        var failures = new List<string>();
        foreach (var profile in profiles)
        {
            ct.ThrowIfCancellationRequested(); progress?.Invoke(profile); ScopeSession? pending = null;
            try
            {
                pending = new ScopeSession(open(profile));
                // Discovery only queries identity; never send BREAK, reset, or hardcopy to unverified devices.
                pending.Identify(ct, 2);
                return new(pending, profile);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException or UnauthorizedAccessException)
            {
                failures.Add(profile.Description + ": " + ex.Message);
                pending?.Dispose();
            }
            catch { pending?.Dispose(); throw; }
        }
        ct.ThrowIfCancellationRequested();
        throw new IOException("TPS2012B bulunamadı. Kabloyu, açık cihazı ve diğer programların portu kullanmadığını kontrol edin.\n" + string.Join("\n", failures.TakeLast(6)));
    }
}
