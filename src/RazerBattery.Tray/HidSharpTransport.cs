using HidSharp;
using RazerBattery.Core;

namespace RazerBattery.Tray;

/// <summary>HID feature-report transport over HidSharp. Not verified against hardware.</summary>
public sealed class HidSharpTransport : IRazerTransport
{
    private readonly HidStream _stream;
    private readonly int _bufferLength;

    private HidSharpTransport(HidStream stream, int bufferLength)
    {
        _stream = stream;
        _bufferLength = bufferLength;
    }

    public static (IRazerTransport? Transport, string? Failure) Open()
    {
        var transport = TryOpen(out var failure);
        return (transport, failure);
    }

    /// <summary>Finds the Viper V4 Pro control interface (the one with a 90-byte report ID 0 feature report).</summary>
    public static HidSharpTransport? TryOpen(out string? failure)
    {
        failure = null;
        var candidates = DeviceList.Local.GetHidDevices(RazerV4Protocol.VendorId)
            .Where(d => d.ProductID is RazerV4Protocol.ProductIdWired or RazerV4Protocol.ProductIdWireless)
            .ToList();
        if (candidates.Count == 0)
        {
            failure = "Viper V4 Pro / dongle not found";
            return null;
        }

        // Prefer the wireless (dongle) interface when both are present.
        foreach (var dev in candidates.OrderByDescending(d => d.ProductID == RazerV4Protocol.ProductIdWireless))
        {
            int featureLen;
            try { featureLen = dev.GetMaxFeatureReportLength(); } catch { continue; }
            if (featureLen < RazerV4Protocol.ReportLength + 1) continue;
            try
            {
                var stream = dev.Open();
                stream.ReadTimeout = 500;
                return new HidSharpTransport(stream, featureLen);
            }
            catch (Exception ex) { failure = ex.Message; }
        }
        failure ??= "No Razer control interface found";
        return null;
    }

    public void Send(byte[] report)
    {
        var buffer = new byte[_bufferLength];
        buffer[0] = RazerV4Protocol.ReportId;
        Array.Copy(report, 0, buffer, 1, Math.Min(report.Length, _bufferLength - 1));
        try { _stream.SetFeature(buffer); }
        catch (IOException ex) { throw new HidTransportException(ex.Message, ex.HResult, ex); }
    }

    public byte[] Receive()
    {
        var buffer = new byte[_bufferLength];
        buffer[0] = RazerV4Protocol.ReportId;
        try { _stream.GetFeature(buffer); }
        catch (IOException ex) { throw new HidTransportException(ex.Message, ex.HResult, ex); }
        return buffer.AsSpan(1, RazerV4Protocol.ReportLength).ToArray();
    }

    public void Dispose() => _stream.Dispose();
}
