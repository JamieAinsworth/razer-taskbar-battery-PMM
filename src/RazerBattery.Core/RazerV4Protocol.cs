namespace RazerBattery.Core;

/// <summary>
/// Razer "V4" 90-byte feature-report protocol used by the Viper V4 Pro,
/// as documented by the OpenMouse project (@openmouse/protocol, razer/v4).
/// </summary>
public static class RazerV4Protocol
{
    public const ushort VendorId = 0x1532;
    public const ushort ProductIdWired = 0x00E5;
    public const ushort ProductIdWireless = 0x00E6;

    public const int ReportLength = 90;
    public const byte ReportId = 0;

    public const byte ClassPower = 0x07;
    public const byte CmdBattery = 0x80;
    public const byte CmdCharging = 0x84;

    public static byte Crc(ReadOnlySpan<byte> report)
    {
        byte crc = 0;
        for (var i = 2; i <= 87; i++) crc ^= report[i];
        return crc;
    }

    public static byte[] BuildReport(byte commandClass, byte commandId, int dataSize, ReadOnlySpan<byte> args = default)
    {
        if (args.Length > 80) throw new ArgumentException("Payload too large.", nameof(args));
        if (dataSize is < 0 or > 80) throw new ArgumentOutOfRangeException(nameof(dataSize));

        var report = new byte[ReportLength];
        report[1] = 0x1F;
        report[5] = (byte)dataSize;
        report[6] = commandClass;
        report[7] = commandId;
        args.CopyTo(report.AsSpan(8));
        report[88] = Crc(report);
        return report;
    }

    public enum ResponseStatus { Busy, Ok, Rejected, NoResponse }

    /// <summary>Validates a response and extracts its argument bytes.</summary>
    public static ResponseStatus ParseResponse(byte[] response, byte commandClass, byte commandId, out byte[] data)
    {
        data = Array.Empty<byte>();
        if (response.Length != ReportLength || response[88] != Crc(response))
            throw new InvalidDataException("Invalid Razer control report (length or CRC mismatch).");

        switch (response[0])
        {
            case 0x02:
                if (response[6] != commandClass || response[7] != commandId)
                    throw new InvalidDataException("Response was for a different command.");
                var size = Math.Min((int)response[5], 80);
                data = response.AsSpan(8, size).ToArray();
                return ResponseStatus.Ok;
            case 0x01:
                return ResponseStatus.Busy;
            case 0x04:
                return ResponseStatus.NoResponse;
            default:
                return ResponseStatus.Rejected;
        }
    }

    /// <summary>The device reports battery as 0..255 in the second data byte.</summary>
    public static double BatteryPercentFromRaw(byte raw) => raw * 100.0 / 255.0;
}

/// <summary>Sends one 90-byte feature report and returns the next 90-byte feature report read back.</summary>
public interface IRazerTransport : IDisposable
{
    void Send(byte[] report);
    byte[] Receive();
}

public sealed class MouseUnreachableException : Exception
{
    public MouseUnreachableException() : base("Mouse not responding (asleep or out of range)") { }
}

public sealed record BatteryReading(double RawPercent, bool Charging);

public sealed class RazerV4Client
{
    private readonly IRazerTransport _transport;
    private readonly int _attempts;
    private readonly TimeSpan _busyDelay;

    public RazerV4Client(IRazerTransport transport, int attempts = 16, TimeSpan? busyDelay = null)
    {
        _transport = transport;
        _attempts = attempts;
        _busyDelay = busyDelay ?? TimeSpan.FromMilliseconds(35);
    }

    public BatteryReading ReadBattery()
    {
        var battery = Command(RazerV4Protocol.ClassPower, RazerV4Protocol.CmdBattery, 2, new byte[] { 0, 0 });
        var charging = Command(RazerV4Protocol.ClassPower, RazerV4Protocol.CmdCharging, 2, new byte[] { 0, 0 });
        var raw = battery.Length > 1 ? battery[1] : (byte)0;
        return new BatteryReading(RazerV4Protocol.BatteryPercentFromRaw(raw), charging.Length > 1 && charging[1] == 1);
    }

    /// <summary>Current report rate in Hz (class 0x00 id 0xC0).</summary>
    public int ReadPollingRate()
    {
        var data = Command(0x00, 0xC0, 2, new byte[] { 1 });
        var code = data.Length > 1 ? data[1] : (byte)0;
        return MouseRates.FromCode(code) ?? throw new InvalidDataException($"Unknown polling code 0x{code:X2}.");
    }

    /// <summary>Sets the report rate (class 0x00 id 0x40) and verifies it by reading it back.</summary>
    public int SetPollingRate(int hz, int settleMs = 150)
    {
        if (!MouseRates.Codes.TryGetValue(hz, out var code))
            throw new ArgumentOutOfRangeException(nameof(hz), "Unsupported polling rate.");
        Command(0x00, 0x40, 2, new byte[] { 1, code });
        if (settleMs > 0) Thread.Sleep(settleMs); // the wireless link reconfigures briefly
        var confirmed = ReadPollingRate();
        if (confirmed != hz) throw new InvalidOperationException($"Mouse kept {confirmed} Hz instead of {hz} Hz.");
        return confirmed;
    }

    private byte[] Command(byte commandClass, byte commandId, int dataSize, byte[] args)
    {
        _transport.Send(RazerV4Protocol.BuildReport(commandClass, commandId, dataSize, args));
        for (var i = 0; i < _attempts; i++)
        {
            var status = RazerV4Protocol.ParseResponse(_transport.Receive(), commandClass, commandId, out var data);
            if (status == RazerV4Protocol.ResponseStatus.Ok) return data;
            if (status == RazerV4Protocol.ResponseStatus.NoResponse)
                throw new MouseUnreachableException();
            if (status == RazerV4Protocol.ResponseStatus.Rejected)
                throw new InvalidOperationException($"Mouse rejected command {commandClass:X2}/{commandId:X2}.");
            if (_busyDelay > TimeSpan.Zero) Thread.Sleep(_busyDelay);
        }
        throw new TimeoutException("The mouse stayed busy; try again shortly.");
    }
}
