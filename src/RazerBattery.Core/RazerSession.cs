namespace RazerBattery.Core;

/// <summary>A HID call failed at the OS level (e.g. GetFeature/SetFeature); usually transient while the dongle or mouse re-links.</summary>
public sealed class HidTransportException : IOException
{
    public HidTransportException(string message, int errorCode, Exception? inner = null) : base(message, inner) => ErrorCode = errorCode;

    /// <summary>HRESULT / Win32 error from the underlying exception, for diagnostics.</summary>
    public int ErrorCode { get; }
}

public sealed class DeviceNotFoundException : IOException
{
    public DeviceNotFoundException(string message) : base(message) { }
}

/// <summary>
/// Serialises all HID access and runs each operation on a freshly opened handle. Transient failures
/// (OS-level HID errors, busy device, dongle not enumerated yet) are retried with a short backoff, reopening the handle each time.
/// A sleeping/out-of-range mouse (<see cref="MouseUnreachableException"/>) is not retried here; callers treat it as a state, not an error.
/// </summary>
public sealed class RazerSession
{
    private readonly Func<(IRazerTransport? Transport, string? Failure)> _open;
    private readonly int _attempts;
    private readonly Func<int, TimeSpan> _backoff;
    private readonly Action<TimeSpan> _sleep;
    private readonly Action<string>? _log;
    private readonly object _gate = new();

    public RazerSession(Func<(IRazerTransport? Transport, string? Failure)> open, int attempts = 3,
        Func<int, TimeSpan>? backoff = null, Action<TimeSpan>? sleep = null, Action<string>? log = null)
    {
        _open = open;
        _attempts = Math.Max(1, attempts);
        _backoff = backoff ?? (n => TimeSpan.FromMilliseconds(250 * n));
        _sleep = sleep ?? Thread.Sleep;
        _log = log;
    }

    public T Execute<T>(Func<RazerV4Client, T> operation)
    {
        lock (_gate)
        {
            Exception? last = null;
            for (var attempt = 1; attempt <= _attempts; attempt++)
            {
                try
                {
                    var (transport, failure) = _open();
                    if (transport is null) throw new DeviceNotFoundException(failure ?? "Mouse not found");
                    using (transport) return operation(new RazerV4Client(transport));
                }
                catch (Exception ex) when (ex is HidTransportException or DeviceNotFoundException or TimeoutException)
                {
                    last = ex;
                    _log?.Invoke($"attempt {attempt}/{_attempts}: {Describe(ex)}");
                    if (attempt < _attempts) _sleep(_backoff(attempt));
                }
            }
            throw last!;
        }
    }

    public static string Describe(Exception ex) =>
        ex is HidTransportException h ? $"{ex.GetType().Name} 0x{h.ErrorCode:X8}: {ex.Message}" : $"{ex.GetType().Name}: {ex.Message}";
}
