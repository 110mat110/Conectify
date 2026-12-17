using Conectify.Services.Shelly.Models.Shelly;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net.WebSockets;
using WsSwitch = Conectify.Services.Shelly.Models.Switch;

namespace Conectify.Services.Shelly.Services;

public class WebsocketCache(IServiceProvider serviceProvider)
{
    /// <summary>
    /// Written by the websocket handlers, read by the dashboard page - hence concurrent.
    /// </summary>
    public ConcurrentDictionary<string, ShellyDeviceCacheItem> Cache = new();

    /// <summary>
    /// Status a device announced before it had identified itself, replayed once it has. Without it
    /// the state in that first message is lost and the device stays silent until someone changes it.
    /// </summary>
    public ConcurrentDictionary<string, Models.ShellyWS> PendingStatus = new();

    /// <summary>
    /// Relay state (0 / 100) or slat position last reported to the server, per sensor. A device repeats its whole
    /// state on every reconnect; this is what tells such a repeat apart from news.
    /// </summary>
    public ConcurrentDictionary<Guid, float> ReportedStates = new();

    /// <summary>Per power sensor - fed by every device's socket on its own thread, hence concurrent.</summary>
    public ConcurrentDictionary<Guid, PowerReportBuffer> PowerBuffers = new();

    public void ProcessInboundDuration(TimeSpan duration)
    {
        var meterFactory = serviceProvider.GetService<IMeterFactory>();
        if (meterFactory is null) return;

            var meter = meterFactory.Create("CustomMeters");
            if (meter is null) return;
            var inboundHistogram = meter.CreateHistogram<double>("Shelly_inbound_reading_time_ms", "ms");
            if(inboundHistogram is null) return;
            // Use pre-created histogram instrument
            inboundHistogram?.Record(duration.TotalMilliseconds);
    }

    public List<Tuple<DateTime, TimeSpan>> OutboundDurations = [];

    public void ProcessOutbandDuration(TimeSpan duration)
    {
        var meterFactory = serviceProvider.GetService<IMeterFactory>();
        if (meterFactory is null) return;

        var meter = meterFactory.Create("CustomMeters");
        if (meter is null) return;
        var outboundHistogram = meter.CreateHistogram<double>("Shelly_outband_reading_time_ms", "ms");
        if (outboundHistogram is null) return;
        // Use pre-created histogram instrument
        outboundHistogram?.Record(duration.TotalMilliseconds);
    }
}

public class ShellyDeviceCacheItem
{
    public required string ShellyId { get; set; }
    public WebSocket? WebSocket { get; set; }
    public required IShelly Shelly { get; set; }

    /// <summary>Model code from Shelly.GetDeviceInfo, e.g. "S3SW-002P16EU".</summary>
    public string? Model { get; set; }
    public string? Firmware { get; set; }
    public string? Mac { get; set; }

    /// <summary>
    /// Where the device's own web UI lives. The device reports it as wifi.sta_ip; until it does,
    /// we fall back to the address its websocket connected from.
    /// </summary>
    public string? IpAddress { get; set; }

    public string? Ssid { get; set; }
    public int? Rssi { get; set; }
    public bool? CloudConnected { get; set; }
    public TimeSpan? Uptime { get; set; }
    public double? TemperatureC { get; set; }

    public DateTimeOffset FirstSeen { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset LastSeen { get; set; } = DateTimeOffset.Now;

    /// <summary>Latest relay state per switch channel.</summary>
    public ConcurrentDictionary<int, bool> SwitchOutputs { get; } = new();

    /// <summary>Latest power draw (W) per switch channel.</summary>
    public ConcurrentDictionary<int, float> SwitchPower { get; } = new();

    /// <summary>Latest power draw (W) per standalone meter channel (pm1 / em).</summary>
    public ConcurrentDictionary<int, float> MeterPower { get; } = new();

    /// <summary>
    /// The device reported a cover:0 component, so it runs in cover mode - its relays can only be driven through
    /// Cover.Open / Cover.Close / Cover.Stop, a Switch.Set would be refused.
    /// </summary>
    public bool IsCover { get; set; }

    /// <summary>Last state the cover reported (open, closed, opening, closing, stopped, calibrating).</summary>
    public string? CoverState { get; set; }

    /// <summary>0-100, known only on a calibrated cover.</summary>
    public int? CoverPosition { get; set; }

    /// <summary>Slats 0-100, known only while slat control is enabled on the device.</summary>
    public float? SlatPosition { get; set; }

    /// <summary>
    /// Which way the motor runs - set both by what the device reports and by the commands sent to it, so a
    /// "stop the other direction" that arrives right after a direction change does not stop the new movement.
    /// </summary>
    public volatile CoverMotion CoverMotion = CoverMotion.Unknown;

    /// <summary>The device has told us its mode (profile, a switch or a cover component) - until then IsCover is a guess.</summary>
    public bool ModeKnown { get; private set; }

    /// <summary>The mode the actuator metadata (IOType / CoverDown) were last brought in line with; null = not yet.</summary>
    public bool? MetadataSyncedForCover { get; set; }

    /// <summary>Keeps a failing metadata sync (server down, CoverDown type missing) from running on every message.</summary>
    public DateTimeOffset LastMetadataSyncFailure { get; set; } = DateTimeOffset.MinValue;

    /// <summary>A Gen1 device - polled over HTTP, it has no socket.</summary>
    public bool IsGen1 => Shelly is ShellyGen1;

    /// <summary>Gen1 only: the last poll got an answer. Without a socket nothing else tells whether the device is there.</summary>
    public bool Reachable { get; set; }

    /// <summary>Gen1 only: why the last poll failed, null while the device answers.</summary>
    public string? PollError { get; set; }

    public bool IsOnline => IsGen1 ? Reachable : WebSocket?.State == WebSocketState.Open;

    public string DisplayName => string.IsNullOrWhiteSpace(Shelly?.Name) ? ShellyId : Shelly.Name;

    public string? WebUrl => string.IsNullOrWhiteSpace(IpAddress) ? null : $"http://{IpAddress}";

    /// <summary>
    /// Folds whatever the device just reported into the state the dashboard renders. Everything is
    /// optional - Shelly sends full status on connect and sparse deltas afterwards, so a field is
    /// only overwritten when the message actually carries it.
    /// </summary>
    /// <param name="source">The socket the message came on - null for the polled status of a Gen1 device.</param>
    public void Record(Models.ShellyWS message, WebSocket? source, string? remoteIp)
    {
        // A reconnecting device keeps its cache entry but arrives on a new socket.
        if (source is not null)
        {
            WebSocket = source;
        }
        LastSeen = DateTimeOffset.Now;

        if (string.IsNullOrWhiteSpace(IpAddress) && !string.IsNullOrWhiteSpace(remoteIp))
        {
            IpAddress = remoteIp;
        }

        if (message.Result is not null)
        {
            Model = message.Result.Model ?? Model;
            Firmware = message.Result.Ver ?? Firmware;
            Mac = message.Result.Mac ?? Mac;

            // Wifi.GetStatus reply.
            if (!string.IsNullOrWhiteSpace(message.Result.StaIp))
            {
                IpAddress = message.Result.StaIp;
            }

            Ssid = message.Result.Ssid ?? Ssid;
            Rssi = message.Result.Rssi ?? Rssi;

            // Asked on every (re)connect, and switching the profile reboots the device - so this catches a change
            // of mode before the first status arrives.
            switch (message.Result.Profile)
            {
                case "switch":
                    EnterSwitchMode();
                    break;
                case "cover":
                    EnterCoverMode();
                    break;
            }
        }

        var parameters = message.Params;
        if (parameters is null)
        {
            return;
        }

        if (parameters.Wifi is not null)
        {
            // The device knows its own LAN address - trust it over the socket's remote address.
            if (!string.IsNullOrWhiteSpace(parameters.Wifi.StaIp))
            {
                IpAddress = parameters.Wifi.StaIp;
            }

            Ssid = parameters.Wifi.Ssid ?? Ssid;
            Rssi = parameters.Wifi.Rssi ?? Rssi;
        }

        if (parameters.Cloud is not null)
        {
            CloudConnected = parameters.Cloud.Connected;
        }

        if (parameters.Sys is not null)
        {
            Mac = parameters.Sys.Mac ?? Mac;
            if (parameters.Sys.Uptime > 0)
            {
                Uptime = TimeSpan.FromSeconds(parameters.Sys.Uptime);
            }
        }

        RecordSwitch(0, parameters.Switch0);
        RecordSwitch(1, parameters.Switch1);
        RecordSwitch(2, parameters.Switch2);
        RecordSwitch(3, parameters.Switch3);
        RecordCover(parameters.Cover0);

        if (parameters.Pm0?.apower is not null)
        {
            MeterPower[parameters.Pm0.Id] = parameters.Pm0.apower.Value;
        }

        if (parameters.em0?.total_act_power is float total)
        {
            MeterPower[0] = Math.Abs(total);
        }
    }

    private void RecordCover(Models.Cover? cover)
    {
        if (cover is null)
        {
            return;
        }

        EnterCoverMode();
        CoverPosition = cover.CurrentPos ?? CoverPosition;
        SlatPosition = cover.SlatPos ?? SlatPosition;
        TemperatureC = cover.Temperature?.TC ?? TemperatureC;

        if (cover.State is not null)
        {
            CoverState = cover.State;
            CoverMotion = ToMotion(cover.State);
        }
    }

    /// <summary>
    /// The cache entry outlives the reconnect that follows a profile change, so the state of the previous mode has
    /// to be dropped - otherwise commands keep going out as Cover.* (or the dashboard keeps showing stale relays).
    /// </summary>
    private void EnterSwitchMode()
    {
        ModeKnown = true;
        if (!IsCover)
        {
            return;
        }

        IsCover = false;
        CoverState = null;
        CoverPosition = null;
        SlatPosition = null;
        CoverMotion = CoverMotion.Unknown;
    }

    private void EnterCoverMode()
    {
        ModeKnown = true;
        if (IsCover)
        {
            return;
        }

        IsCover = true;
        SwitchOutputs.Clear();
        SwitchPower.Clear();
    }

    public static CoverMotion ToMotion(string state) => state switch
    {
        "opening" => CoverMotion.Opening,
        "closing" => CoverMotion.Closing,
        _ => CoverMotion.Stopped,
    };

    private void RecordSwitch(int channel, WsSwitch? sw)
    {
        if (sw is null)
        {
            return;
        }

        // A device in cover mode has no switch component - one reporting a switch runs in switch mode.
        EnterSwitchMode();

        // A NotifyStatus carries only what changed - one about the temperature or energy has no output,
        // and that says nothing about the relay.
        if (sw.Output is bool output)
        {
            SwitchOutputs[channel] = output;
        }

        TemperatureC = sw.Temperature?.TC ?? TemperatureC;

        if (sw.apower is float watts)
        {
            SwitchPower[channel] = watts;
        }
    }
}

public enum CoverMotion
{
    Unknown,
    Stopped,
    Opening,
    Closing,
}
