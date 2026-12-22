namespace LightSourceMonitor.Models;

public class DriverSettings
{
    // Supported values: Simulated, Hardware
    public string Mode { get; set; } = "Simulated";

    // Argument used by PD driver Open(...).
    public string PdOpenArgument { get; set; } = "SIM";

    // WM configuration XML path, e.g. .\\config\\UDL_WM.xml
    public string WmConfigXmlPath { get; set; } = "";

    // Optional multi-device configuration for PD. If empty, single-device fallback is used.
    public List<PdDeviceSettings> Devices { get; set; } = new();

    // Optional multi-device configuration for WBA. Completely independent from PD.
    public List<WbaDeviceSettings> WbaDevices { get; set; } = new();

    public List<PdDeviceSettings> GetEffectiveDevices()
    {
        var configured = Devices
            .Where(d => d.Enabled)
            .ToList();

        if (configured.Count > 0)
            return configured;

        var fallbackDeviceSn = string.Equals(Mode, "Simulated", StringComparison.OrdinalIgnoreCase)
            ? "SIM-PD-001"
            : "PD-001";

        return
        [
            new PdDeviceSettings
            {
                DeviceSN = fallbackDeviceSn,
                UsbAddress = string.IsNullOrWhiteSpace(PdOpenArgument) ? "SIM" : PdOpenArgument,
                WmConfigXmlPath = WmConfigXmlPath,
                Enabled = true
            }
        ];
    }

    public DriverSettingsValidationResult ValidateConfiguration()
    {
        var result = new DriverSettingsValidationResult();
        var devices = GetEffectiveDevices();

        if (devices.Count == 0)
        {
            result.Errors.Add(Services.Localization.L10n.Get("Driver.ErrNoDevices"));
            return result;
        }

        var duplicateDeviceSn = devices
            .GroupBy(d => d.DeviceSN, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();
        foreach (var deviceSn in duplicateDeviceSn)
            result.Errors.Add(Services.Localization.L10n.GetFormat("Driver.ErrDupDeviceSn", deviceSn));

        var duplicateUsbAddress = devices
            .Where(d => !string.IsNullOrWhiteSpace(d.UsbAddress))
            .GroupBy(d => d.UsbAddress, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();
        foreach (var usbAddress in duplicateUsbAddress)
            result.Errors.Add(Services.Localization.L10n.GetFormat("Driver.ErrDupUsbAddress", usbAddress));

        var totalEnabledChannels = 0;
        var isHardware = string.Equals(Mode, "Hardware", StringComparison.OrdinalIgnoreCase);

        foreach (var device in devices)
        {
            if (string.IsNullOrWhiteSpace(device.DeviceSN))
                result.Errors.Add(Services.Localization.L10n.Get("Driver.ErrEmptyDeviceSn"));

            if (string.IsNullOrWhiteSpace(device.UsbAddress))
                result.Errors.Add(Services.Localization.L10n.GetFormat("Driver.ErrEmptyUsbAddress", device.DeviceSN));

            if (!string.IsNullOrWhiteSpace(device.UsbAddress) &&
                device.UsbAddress.Contains("REPLACE_WITH", StringComparison.OrdinalIgnoreCase))
                result.Errors.Add(Services.Localization.L10n.GetFormat("Driver.ErrPlaceholderUsbAddress", device.DeviceSN));

            if (isHardware)
            {
                var trimmedAddress = device.UsbAddress.Trim();
                if (string.Equals(trimmedAddress, "SIM", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(trimmedAddress, "REAL", StringComparison.OrdinalIgnoreCase))
                    result.Errors.Add(Services.Localization.L10n.GetFormat("Driver.ErrSampleUsbAddress", device.DeviceSN, device.UsbAddress));

                if (device.DeviceSN.StartsWith("SIM-", StringComparison.OrdinalIgnoreCase))
                    result.Warnings.Add(Services.Localization.L10n.GetFormat("Driver.WarnSimPrefixSn", device.DeviceSN));
            }

            var enabledChannels = device.Channels
                .Where(c => c.IsEnabled)
                .ToList();
            totalEnabledChannels += enabledChannels.Count;

            if (device.Channels.Count == 0)
                result.Warnings.Add(Services.Localization.L10n.GetFormat("Driver.WarnNoChannels", device.DeviceSN));

            if (enabledChannels.Count == 0)
                result.Warnings.Add(Services.Localization.L10n.GetFormat("Driver.WarnNoEnabledChannels", device.DeviceSN));

            var duplicateChannelIndex = enabledChannels
                .GroupBy(c => c.ChannelIndex)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .OrderBy(i => i)
                .ToList();
            foreach (var channelIndex in duplicateChannelIndex)
                result.Errors.Add(Services.Localization.L10n.GetFormat("Driver.ErrDupChannelIndex", device.DeviceSN, channelIndex));
        }

        if (totalEnabledChannels == 0)
            result.Errors.Add(Services.Localization.L10n.Get("Driver.ErrNoEnabledChannelsTotal"));

        return result;
    }

    public List<WbaDeviceSettings> GetEffectiveWbaDevices()
    {
        return WbaDevices
            .Where(d => d.Enabled)
            .ToList();
    }
}

public class DriverSettingsValidationResult
{
    public List<string> Errors { get; } = new();
    public List<string> Warnings { get; } = new();
    public bool IsValid => Errors.Count == 0;
}

public class PdDeviceSettings
{
    public string DeviceSN { get; set; } = "";
    public string UsbAddress { get; set; } = "";
    public string WmConfigXmlPath { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public List<PdChannelSettings> Channels { get; set; } = new();
}

public class WbaDeviceSettings
{
    public string DeviceSN { get; set; } = "";
    public string ComPort { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public class PdChannelSettings
{
    public int ChannelIndex { get; set; }
    public string ChannelName { get; set; } = "";
    public double SpecWavelength { get; set; }
    public double SpecPowerMin { get; set; }
    public double SpecPowerMax { get; set; }
    public double AlarmDelta { get; set; } = 0.15;
    public bool IsEnabled { get; set; } = true;
}
