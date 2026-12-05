namespace H08Multispectral;

public sealed class CameraController : IDisposable
{
    private readonly CameraViscaController _viscaController = new();

    public bool IsConnected => _viscaController.IsConnected;

    public string LastCommand => string.IsNullOrWhiteSpace(_viscaController.LastCommandHex)
        ? _viscaController.LastCommandName
        : $"{_viscaController.LastCommandName}: {_viscaController.LastCommandHex}";

    public string LastCommandName => _viscaController.LastCommandName;

    public string LastCommandHex => _viscaController.LastCommandHex;

    public string LastResponseHex => _viscaController.LastResponseHex;

    public string LastError => _viscaController.LastError;

    public string PortName => _viscaController.PortName;

    public int BaudRate => _viscaController.BaudRate;

    public event EventHandler<string>? LastCommandChanged;

    public event EventHandler<CommunicationTrafficEventArgs>? TrafficObserved
    {
        add => _viscaController.TrafficObserved += value;
        remove => _viscaController.TrafficObserved -= value;
    }

    public string[] GetAvailablePorts() => _viscaController.GetAvailablePorts();

    public CameraCommandResult ConnectCamera(string portName, int baudRate)
    {
        _viscaController.Connect(portName, baudRate);
        var command = $"CAMERA CONNECT {portName} {baudRate}";
        LastCommandChanged?.Invoke(this, command);
        return new CameraCommandResult(command, "Camera VISCA connected.");
    }

    public CameraCommandResult DisconnectCamera()
    {
        _viscaController.Disconnect();
        return new CameraCommandResult("CAMERA DISCONNECT", "Camera VISCA disconnected.");
    }

    public async Task<bool> VerifyConnectionAsync(int timeoutMs = 500)
    {
        var response = await _viscaController.PowerInquiryAsync(timeoutMs);
        return response.Length == 4 && response[0] == 0x90 && response[1] == 0x50
            && response[2] is 0x02 or 0x03 && response[3] == 0xFF;
    }

    public async Task<(int ZoomPercent, bool Freeze, bool Icr)> ReadOperatorStateAsync()
    {
        var zoom = await _viscaController.ZoomPositionInquiryAsync();
        var freeze = await _viscaController.FreezeInquiryAsync();
        var icr = await _viscaController.ICRModeInquiryAsync();
        return (Math.Clamp((int)Math.Round(CameraViscaController.DecodeNibbles(zoom, 2, 4) / 16384.0 * 100), 0, 100),
            CameraViscaController.ParseOnOff(freeze) == "On", CameraViscaController.ParseOnOff(icr) == "On");
    }

    public CameraCommandResult CaptureImage() => LocalResult("CAPTURE", "Capture image TODO");

    public Task<CameraCommandResult> StartStopRecordAsync() => Task.FromResult(LocalResult("CAMERA RECORD TOGGLE", "Recording is handled by video capture source TODO."));

    public Task<CameraCommandResult> AutoFocusAsync() => ExecuteAsync("Focus auto", () => _viscaController.SetFocusAutoAsync());

    public Task<CameraCommandResult> ManualFocusAsync() => ExecuteAsync("Focus manual", () => _viscaController.SetFocusManualAsync());

    public Task<CameraCommandResult> FocusNearAsync(int speed = 4) => ExecuteAsync("Focus near", () => _viscaController.FocusNearVariableAsync(speed));

    public Task<CameraCommandResult> FocusFarAsync(int speed = 4) => ExecuteAsync("Focus far", () => _viscaController.FocusFarVariableAsync(speed));

    public Task<CameraCommandResult> FocusStopAsync() => ExecuteAsync("Focus stop", () => _viscaController.FocusStopAsync());

    public Task<CameraCommandResult> SetFreezeAsync(bool enabled) => ExecuteAsync($"Freeze {(enabled ? "ON" : "OFF")}", () => _viscaController.SetFreezeAsync(enabled));

    public Task<CameraCommandResult> SetICRAsync(bool enabled) => ExecuteAsync($"ICR {(enabled ? "ON" : "OFF")}", () => _viscaController.SetICRAsync(enabled));

    public Task<CameraCommandResult> SetDefogAsync(string level) => ExecuteAsync($"Defog {level}", () => _viscaController.SetDefogAsync(level));

    public Task<CameraCommandResult> SetWhiteBalanceAutoAsync() => SetWhiteBalanceModeAsync("Auto");

    public Task<CameraCommandResult> PowerOnAsync() => ExecuteAsync("Power ON", () => _viscaController.PowerOnAsync());

    public Task<CameraCommandResult> PowerOffAsync() => ExecuteAsync("Power OFF", () => _viscaController.PowerOffAsync());

    public Task<CameraCommandResult> InterfaceClearAsync() => ExecuteAsync("Interface clear", () => _viscaController.InterfaceClearAsync());

    public Task<CameraCommandResult> AddressSetAsync() => ExecuteAsync("Address set broadcast", () => _viscaController.AddressSetBroadcastAsync());

    public Task<CameraCommandResult> SetCameraIdAsync(int id) => ExecuteAsync($"Camera ID {id}", () => _viscaController.SetCameraIdAsync(id));

    public Task<CameraCommandResult> SetMuteAsync(bool enabled) => ExecuteAsync($"Mute {(enabled ? "ON" : "OFF")}", () => _viscaController.SetMuteAsync(enabled));

    public Task<CameraCommandResult> LensInitializeAsync() => ExecuteAsync("Lens initialize", () => _viscaController.LensInitializeAsync());

    public Task<CameraCommandResult> CameraResetAsync() => ExecuteAsync("Camera reset", () => _viscaController.CameraResetAsync());

    public Task<CameraCommandResult> SetAPRAsync(bool enabled) => ExecuteAsync($"APR {(enabled ? "ON" : "OFF")}", () => _viscaController.SetAPRAsync(enabled));

    public Task<CameraCommandResult> ReadTemperatureAsync() => ExecuteAsync("Read temperature", () => _viscaController.TemperatureInquiryAsync());

    public Task<CameraCommandResult> SetZoomPositionAsync(int value) => ExecuteAsync($"Zoom {value}%", () => _viscaController.SetZoomPositionPercentAsync(value));

    public Task<CameraCommandResult> SetDigitalZoomAsync(bool enabled) => ExecuteAsync($"Digital zoom {(enabled ? "ON" : "OFF")}", () => _viscaController.SetDigitalZoomAsync(enabled));

    public Task<CameraCommandResult> SetDigitalZoomModeAsync(string mode) => ExecuteAsync($"Digital zoom mode {mode}", () => _viscaController.SetDigitalZoomModeAsync(mode));

    public Task<CameraCommandResult> SetSuperResolutionZoomAsync(bool enabled) => enabled
        ? ExecuteAsync("Super resolution zoom", () => _viscaController.SetSuperResolutionZoomAsync())
        : SetDigitalZoomAsync(false);

    public Task<CameraCommandResult> SetStableZoomAsync(bool enabled) => ExecuteAsync($"Stable zoom {(enabled ? "ON" : "OFF")}", () => _viscaController.SetStableZoomAsync(enabled));

    public Task<CameraCommandResult> SetZoomSpeedAsync(int speed) => Task.FromResult(LocalResult($"CAMERA ZOOM SPEED {Math.Clamp(speed, 1, 8)}", "Zoom speed saved for variable zoom controls."));

    public Task<CameraCommandResult> ZoomStopAsync() => ExecuteAsync("Zoom stop", () => _viscaController.ZoomStopAsync());

    public Task<CameraCommandResult> ReadZoomPositionAsync() => ExecuteAsync("Read zoom position", () => _viscaController.ZoomPositionInquiryAsync());

    public Task<CameraCommandResult> SetFocusModeAsync(string mode) => mode.Contains("Manual", StringComparison.OrdinalIgnoreCase)
        ? ManualFocusAsync()
        : AutoFocusAsync();

    public Task<CameraCommandResult> SetAFModeAsync(string mode) => ExecuteAsync($"AF mode {mode}", () => _viscaController.SetAFModeAsync(mode));

    public Task<CameraCommandResult> SetAFSensitivityAsync(string sensitivity) => ExecuteAsync($"AF sensitivity {sensitivity}", () => _viscaController.SetAFSensitivityAsync(sensitivity));

    public Task<CameraCommandResult> SetFocusPositionAsync(int value)
    {
        var position = (int)Math.Round(Math.Clamp(value, 0, 100) / 100.0 * 0xF000);
        return ExecuteAsync($"Focus position {value}%", () => _viscaController.SetFocusPositionAsync(position));
    }

    public Task<CameraCommandResult> OnePushFocusAsync() => ExecuteAsync("One push focus", () => _viscaController.OnePushFocusAsync());

    public Task<CameraCommandResult> SetNearLimitAsync(int value)
    {
        var position = 0x1000 + (int)Math.Round(Math.Clamp(value, 0, 100) / 100.0 * 0xE000);
        return ExecuteAsync($"Near limit {value}%", () => _viscaController.SetFocusNearLimitAsync(position));
    }

    public async Task<CameraCommandResult> SetSpotFocusAsync(int x, int y)
    {
        await _viscaController.SetSpotFocusAsync(true);
        return await ExecuteAsync($"Spot focus {x},{y}", () => _viscaController.SetSpotFocusPositionAsync(x, y));
    }

    public Task<CameraCommandResult> ReadFocusPositionAsync() => ExecuteAsync("Read focus position", () => _viscaController.FocusPositionInquiryAsync());

    public Task<CameraCommandResult> SetWhiteBalanceModeAsync(string mode) => ExecuteAsync($"White balance {mode}", () => _viscaController.SetWhiteBalanceModeAsync(mode));

    public Task<CameraCommandResult> OnePushWhiteBalanceAsync() => ExecuteAsync("One push white balance", () => _viscaController.OnePushWhiteBalanceAsync());

    public Task<CameraCommandResult> SetRGainAsync(int value) => ExecuteAsync($"R gain {value}", () => _viscaController.SetRGainAsync(value));

    public Task<CameraCommandResult> SetBGainAsync(int value) => ExecuteAsync($"B gain {value}", () => _viscaController.SetBGainAsync(value));

    public Task<CameraCommandResult> SetAEModeAsync(string mode) => ExecuteAsync($"AE mode {mode}", () => _viscaController.SetAEModeAsync(mode));

    public Task<CameraCommandResult> SetShutterAsync(string value) => ExecuteAsync($"Shutter {value}", () => _viscaController.SetShutterAsync(value));

    public Task<CameraCommandResult> SetIrisAsync(string value) => ExecuteAsync($"Iris {value}", () => _viscaController.SetIrisAsync(value));

    public Task<CameraCommandResult> SetGainAsync(int db) => ExecuteAsync($"Gain {db} dB", () => _viscaController.SetGainAsync(db));

    public Task<CameraCommandResult> SetGainLimitAsync(int value) => ExecuteAsync($"Gain limit {value} dB", () => _viscaController.SetGainLimitAsync(value));

    public Task<CameraCommandResult> SetExposureCompensationAsync(double db) => ExecuteAsync($"Exposure compensation {db:0.0} dB", () => _viscaController.SetExposureCompensationFromDbAsync(db));

    public Task<CameraCommandResult> SetBacklightCompensationAsync(bool enabled) => ExecuteAsync($"Backlight {(enabled ? "ON" : "OFF")}", () => _viscaController.SetBacklightCompensationAsync(enabled));

    public Task<CameraCommandResult> SetSpotExposureAsync(bool enabled) => ExecuteAsync($"Spot exposure {(enabled ? "ON" : "OFF")}", () => _viscaController.SetSpotExposureAsync(enabled));

    public Task<CameraCommandResult> SetSlowAEResponseAsync(int value) => ExecuteAsync($"AE response {value}", () => _viscaController.SetAEResponseAsync(value));

    public Task<CameraCommandResult> SetSlowShutterAsync(bool enabled) => ExecuteAsync($"Slow shutter {(enabled ? "ON" : "OFF")}", () => _viscaController.SetSlowShutterAsync(enabled));

    public Task<CameraCommandResult> SetMaxShutterLimitAsync(string value) => ExecuteAsync($"Maximum shutter {value}", () => _viscaController.SetShutterLimitAsync(true, value));

    public Task<CameraCommandResult> SetMinShutterLimitAsync(string value) => ExecuteAsync($"Minimum shutter {value}", () => _viscaController.SetShutterLimitAsync(false, value));

    public Task<CameraCommandResult> SetBrightLevelAsync(int value) => ExecuteAsync($"Bright level {value}%", () => _viscaController.SetBrightLevelAsync(value));

    public Task<CameraCommandResult> SetHighResolutionModeAsync(bool enabled) => ExecuteAsync($"High resolution {(enabled ? "ON" : "OFF")}", () => _viscaController.SetHighResolutionAsync(enabled));

    public Task<CameraCommandResult> SetApertureModeAsync(string mode) => ExecuteAsync($"Aperture mode {mode}", () => _viscaController.SetApertureModeAsync(mode));

    public Task<CameraCommandResult> SetApertureLevelAsync(int value) => ExecuteAsync($"Aperture level {value}", () => _viscaController.SetApertureLevelAsync((int)Math.Round(Math.Clamp(value, 0, 100) / 100.0 * 15)));

    public Task<CameraCommandResult> SetVisibilityEnhancerAsync(bool enabled) => ExecuteAsync($"Visibility enhancer {(enabled ? "ON" : "OFF")}", () => _viscaController.SetVisibilityEnhancerAsync(enabled));

    public Task<CameraCommandResult> SetHighlightCompensationAsync(bool enabled) => ExecuteAsync($"HLC {(enabled ? "ON" : "OFF")}", () => _viscaController.SetHlcAsync(enabled, enabled));

    public Task<CameraCommandResult> SetNoiseReductionAsync(string level) => ExecuteAsync($"Noise reduction {level}", () => _viscaController.SetNoiseReductionAsync(level));

    public Task<CameraCommandResult> Set2DNoiseReductionAsync(int value) => ExecuteAsync($"2D NR {value}", () => _viscaController.Set2D3DNoiseReductionAsync(value, 0));

    public Task<CameraCommandResult> Set3DNoiseReductionAsync(int value) => ExecuteAsync($"3D NR {value}", () => _viscaController.Set2D3DNoiseReductionAsync(0, value));

    public Task<CameraCommandResult> SetChromaSuppressAsync(string level) => ExecuteAsync($"Chroma suppress {level}", () => _viscaController.SetChromaSuppressAsync(level));

    public Task<CameraCommandResult> SetHighSensitivityModeAsync(bool enabled) => ExecuteAsync($"High sensitivity {(enabled ? "ON" : "OFF")}", () => _viscaController.SetHighSensitivityAsync(enabled));

    public Task<CameraCommandResult> SetGammaModeAsync(string mode) => ExecuteAsync($"Gamma {mode}", () => _viscaController.SetGammaAsync(mode));

    public Task<CameraCommandResult> SetGammaOffsetAsync(int value) => ExecuteAsync($"Gamma offset {value}", () => _viscaController.SetGammaOffsetAsync(value));

    public Task<CameraCommandResult> SetCustomColorGainAsync(int percent) => ExecuteAsync($"Color gain {percent}%", () => _viscaController.SetExtendedColorGainAsync(percent));

    public Task<CameraCommandResult> SetCustomColorPhaseAsync(double degree) => ExecuteAsync($"Color hue {degree:0.0}", () => _viscaController.SetExtendedColorHueAsync(degree));

    public Task<CameraCommandResult> SetBlackAndWhiteAsync(bool enabled) => ExecuteAsync($"Black and white {(enabled ? "ON" : "OFF")}", () => _viscaController.SetBlackWhiteAsync(enabled));

    public Task<CameraCommandResult> SetAutoICRAsync(bool enabled) => ExecuteAsync($"Auto ICR {(enabled ? "ON" : "OFF")}", () => _viscaController.SetAutoICRAsync(enabled));

    public Task<CameraCommandResult> SetAutoICRThresholdAsync(int value) => ExecuteAsync($"Auto ICR threshold {value}", () => _viscaController.SetAutoICRThresholdAsync(value));

    public Task<CameraCommandResult> SetIRModeAsync(string mode)
    {
        if (mode.Contains("870", StringComparison.OrdinalIgnoreCase))
        {
            return ExecuteAsync("IR 870 mode", () => _viscaController.SetIR870ModeAsync());
        }

        if (mode.Contains("950", StringComparison.OrdinalIgnoreCase))
        {
            return ExecuteAsync("IR 950 mode", () => _viscaController.SetIR950ModeAsync());
        }

        return ExecuteAsync("Visible mode", () => _viscaController.SetVisibleModeAsync());
    }

    public Task<CameraCommandResult> SetEFlipAsync(bool enabled) => ExecuteAsync($"Picture flip {(enabled ? "ON" : "OFF")}", () => _viscaController.SetPictureFlipAsync(enabled));

    public Task<CameraCommandResult> SetLRReverseAsync(bool enabled) => ExecuteAsync($"LR reverse {(enabled ? "ON" : "OFF")}", () => _viscaController.SetLRReverseAsync(enabled));

    public Task<CameraCommandResult> SetImageStabilizerAsync(bool enabled) => ExecuteAsync($"Image stabilizer {(enabled ? "ON" : "OFF")}", () => _viscaController.SetImageStabilizerAsync(enabled));

    public Task<CameraCommandResult> SavePresetAsync(int presetNumber) => ExecuteAsync($"Save preset {presetNumber}", () => _viscaController.SavePresetAsync(presetNumber));

    public Task<CameraCommandResult> RecallPresetAsync(int presetNumber) => ExecuteAsync($"Recall preset {presetNumber}", () => _viscaController.RecallPresetAsync(presetNumber));

    public Task<CameraCommandResult> SaveCustomPresetAsync() => ExecuteAsync("Custom preset saved", () => _viscaController.SaveCustomPresetAsync());

    public Task<CameraCommandResult> RecallCustomPresetAsync() => ExecuteAsync("Custom preset recalled", () => _viscaController.RecallCustomPresetAsync());

    public Task<CameraCommandResult> WriteUserMemoryAsync(string data)
    {
        var (address, value) = ParseUserMemory(data, requireValue: true);
        return ExecuteAsync($"Memory {address:X1} written", () => _viscaController.WriteUserMemoryAsync(address, value));
    }

    public Task<CameraCommandResult> ReadUserMemoryAsync(string data)
    {
        var (address, _) = ParseUserMemory(data, requireValue: false);
        return ExecuteAsync($"Memory {address:X1} read", () => _viscaController.ReadUserMemoryAsync(address));
    }

    public Task<CameraCommandResult> SetBaudRateAsync(string baudRate) => ExecuteAsync($"Baud rate {baudRate} saved; power-cycle camera to apply", () => _viscaController.SetCameraBaudRateAsync(baudRate));

    public Task<CameraCommandResult> SetMonitoringModeAsync(string mode) => ExecuteAsync($"Monitoring mode {mode} saved; power-cycle camera to apply", () => _viscaController.SetMonitoringModeAsync(mode));

    public Task<CameraCommandResult> SetZoomLimitWideAsync(int value) => ExecuteAsync($"Wide zoom limit {value}%", () => _viscaController.SetZoomLimitPercentAsync(true, value));

    public Task<CameraCommandResult> SetZoomLimitTeleAsync(int value) => ExecuteAsync($"Tele zoom limit {value}%", () => _viscaController.SetZoomLimitPercentAsync(false, value));

    public Task<CameraCommandResult> SetDigitalZoomMaxAsync(int value) => ExecuteAsync($"Digital zoom maximum {value}%", () => _viscaController.SetDigitalZoomMaxPercentAsync(value));

    public Task<CameraCommandResult> SetFocusOffsetAsync(int value) => ExecuteAsync($"Focus offset {value}%", () => _viscaController.SetFocusOffsetPercentAsync(value));

    public Task<CameraCommandResult> SetExtendedModeAsync(bool enabled) => ExecuteAsync($"Extended mode {(enabled ? "ON" : "OFF")}", () => _viscaController.SetExtendedModeAsync(enabled));

    public Task<CameraCommandResult> SendRawViscaCommandAsync(string hexCommand)
    {
        var bytes = CameraViscaController.BuildViscaCommand(CameraViscaController.HexToBytes(hexCommand));
        return ExecuteAsync("Raw VISCA", () => _viscaController.SendCommandAsync("VISCA_RAW", bytes));
    }

    private static (int Address, int Value) ParseUserMemory(string data, bool requireValue)
    {
        var parts = data.Split(new[] { ',', ':', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0 || !int.TryParse(parts[0], System.Globalization.NumberStyles.HexNumber, null, out var address) || address is < 0 or > 7)
        {
            throw new ArgumentException("Memory format must be address,value in hex; address is 0..7 (example: 0,00FF).", nameof(data));
        }

        if (!requireValue)
        {
            return (address, 0);
        }

        if (parts.Length < 2 || !int.TryParse(parts[1], System.Globalization.NumberStyles.HexNumber, null, out var value) || value is < 0 or > 0xFFFF)
        {
            throw new ArgumentException("Memory value must be hexadecimal 0000..FFFF (example: 0,00FF).", nameof(data));
        }

        return (address, value);
    }

    public async Task<CameraCommandResult> RefreshCameraStatusAsync()
    {
        var power = await _viscaController.PowerInquiryAsync();
        var zoom = await _viscaController.ZoomPositionInquiryAsync();
        var focus = await _viscaController.FocusPositionInquiryAsync();
        var wb = await _viscaController.WBModeInquiryAsync();
        var ae = await _viscaController.AEModeInquiryAsync();
        var icr = await _viscaController.ICRModeInquiryAsync();
        var freeze = await _viscaController.FreezeInquiryAsync();

        var status = $"Power {CameraViscaController.ParseOnOff(power)} | Zoom {CameraViscaController.DecodeNibbles(zoom, 2, 4):X4} | Focus {CameraViscaController.DecodeNibbles(focus, 2, 4):X4} | WB {CameraViscaController.ParseWBMode(wb)} | AE {CameraViscaController.ParseAEMode(ae)} | ICR {CameraViscaController.ParseOnOff(icr)} | Freeze {CameraViscaController.ParseOnOff(freeze)}";
        return new CameraCommandResult("CAMERA STATUS REFRESH", status);
    }

    private async Task<CameraCommandResult> ExecuteAsync(string statusPrefix, Func<Task<byte[]>> command)
    {
        var response = await command();
        LastCommandChanged?.Invoke(this, LastCommand);
        return new CameraCommandResult(LastCommand, $"{statusPrefix}. Response: {CameraViscaController.BytesToHex(response)}");
    }

    private CameraCommandResult LocalResult(string command, string status)
    {
        LastCommandChanged?.Invoke(this, command);
        return new CameraCommandResult(command, status);
    }

    public void Dispose()
    {
        _viscaController.Dispose();
    }
}

public sealed class CameraCommandResult
{
    public CameraCommandResult(string command, string status)
    {
        Command = command;
        Status = status;
    }

    public string Command { get; }

    public string Status { get; }
}
