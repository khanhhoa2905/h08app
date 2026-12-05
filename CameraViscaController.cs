using System.IO;
using System.IO.Ports;
using System.Diagnostics;

namespace H08Multispectral;

public sealed class CameraViscaController : IDisposable
{
    private readonly SemaphoreSlim _commandLock = new(1, 1);
    private SerialPort? _serialPort;

    public bool IsConnected => _serialPort?.IsOpen == true;

    public string PortName { get; private set; } = string.Empty;

    public int BaudRate { get; private set; } = 9600;

    public string LastCommandName { get; private set; } = string.Empty;

    public string LastCommandHex { get; private set; } = string.Empty;

    public string LastResponseHex { get; private set; } = string.Empty;

    public string LastError { get; private set; } = string.Empty;

    public event EventHandler<CommunicationTrafficEventArgs>? TrafficObserved;

    public string[] GetAvailablePorts()
    {
        return SerialPort.GetPortNames().OrderBy(port => port).ToArray();
    }

    public void Connect(string portName, int baudRate)
    {
        Disconnect();

        PortName = portName;
        BaudRate = baudRate;
        LastError = string.Empty;

        if (string.IsNullOrWhiteSpace(portName))
        {
            throw new ArgumentException("Camera COM port is empty.", nameof(portName));
        }

        _serialPort = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.One)
        {
            Handshake = Handshake.None,
            ReadTimeout = 1000,
            WriteTimeout = 1000
        };

        _serialPort.Open();
    }

    public void Disconnect()
    {
        if (_serialPort is null)
        {
            return;
        }

        try
        {
            if (_serialPort.IsOpen)
            {
                _serialPort.Close();
            }
        }
        finally
        {
            _serialPort.Dispose();
            _serialPort = null;
        }
    }

    public async Task<byte[]> SendCommandAsync(string commandName, byte[] command, bool waitForCompletion = true, int responseTimeoutMs = 1000)
    {
        if (!IsConnected)
        {
            throw new InvalidOperationException("Camera VISCA is not connected.");
        }

        await _commandLock.WaitAsync();
        try
        {
            LastCommandName = commandName;
            LastCommandHex = BytesToHex(command);
            LastResponseHex = string.Empty;
            LastError = string.Empty;
            TrafficObserved?.Invoke(this, new CommunicationTrafficEventArgs("Camera", "TX", commandName, LastCommandHex));

            var port = _serialPort ?? throw new InvalidOperationException("Camera serial port is not initialized.");
            await port.BaseStream.WriteAsync(command.AsMemory(0, command.Length));
            await port.BaseStream.FlushAsync();

            var firstPacket = await ReadViscaPacketAsync(responseTimeoutMs);
            var firstPacketHex = BytesToHex(firstPacket);
            TrafficObserved?.Invoke(this, new CommunicationTrafficEventArgs("Camera", "RX", commandName, firstPacketHex));
            if (IsError(firstPacket))
            {
                LastResponseHex = firstPacketHex;
                LastError = $"VISCA error: {LastResponseHex}";
                throw new InvalidOperationException(LastError);
            }

            if (!waitForCompletion || !IsAck(firstPacket))
            {
                LastResponseHex = firstPacketHex;
                return firstPacket;
            }

            var completionPacket = await ReadViscaPacketAsync();
            var completionPacketHex = BytesToHex(completionPacket);
            TrafficObserved?.Invoke(this, new CommunicationTrafficEventArgs("Camera", "RX", commandName, completionPacketHex));
            LastResponseHex = $"{firstPacketHex} | {completionPacketHex}";

            if (IsError(completionPacket))
            {
                LastError = $"VISCA error: {BytesToHex(completionPacket)}";
                throw new InvalidOperationException(LastError);
            }

            return completionPacket;
        }
        catch (TimeoutException ex)
        {
            LastError = ex.Message;
            throw;
        }
        catch (IOException ex)
        {
            LastError = ex.Message;
            throw;
        }
        finally
        {
            _commandLock.Release();
        }
    }

    public async Task<byte[]> SendInquiryAsync(string commandName, byte[] inquiry, int timeoutMs = 1000)
    {
        return await SendCommandAsync(commandName, inquiry, waitForCompletion: false, responseTimeoutMs: timeoutMs);
    }

    public async Task<byte[]> ReadViscaPacketAsync(int timeoutMs = 1000)
    {
        if (_serialPort is null)
        {
            throw new InvalidOperationException("Camera serial port is not initialized.");
        }

        var port = _serialPort;
        // SerialStream.ReadAsync cancellation is not reliable on all Windows USB
        // drivers. A synchronous read on a worker gives probing a real deadline,
        // with no abandoned read consuming the next command's reply.
        return await Task.Run(() =>
        {
            var buffer = new List<byte>();
            var elapsed = Stopwatch.StartNew();
            var previousTimeout = port.ReadTimeout;
            try
            {
                while (elapsed.ElapsedMilliseconds < timeoutMs)
                {
                    port.ReadTimeout = Math.Max(1, Math.Min(100, timeoutMs - (int)elapsed.ElapsedMilliseconds));
                    int value;
                    try { value = port.ReadByte(); }
                    catch (TimeoutException) { continue; }
                    if (value < 0) continue;
                    if ((value & 0x80) != 0 && value != 0xFF) buffer.Clear();
                    if (buffer.Count == 0 && (value & 0x80) == 0) continue;
                    if (buffer.Count >= 16) buffer.Clear();
                    buffer.Add((byte)value);
                    if (value == 0xFF && buffer.Count >= 3) return buffer.ToArray();
                }
                throw new TimeoutException("Camera response timeout.");
            }
            finally { if (port.IsOpen) port.ReadTimeout = previousTimeout; }
        });
    }

    public static string BytesToHex(byte[] data)
    {
        return string.Join(" ", data.Select(value => value.ToString("X2")));
    }

    public static byte[] HexToBytes(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            throw new ArgumentException("Raw VISCA command is empty.", nameof(hex));
        }

        var tokens = hex.Split(new[] { ' ', ',', '-', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var bytes = new byte[tokens.Length];
        for (var index = 0; index < tokens.Length; index++)
        {
            if (tokens[index].Length != 2 ||
                !byte.TryParse(tokens[index], System.Globalization.NumberStyles.HexNumber, null, out bytes[index]))
            {
                throw new ArgumentException($"Invalid VISCA hex byte: {tokens[index]}", nameof(hex));
            }
        }

        return bytes;
    }

    public static byte[] BuildViscaCommand(params byte[] bytes)
    {
        if (bytes.Length == 0 || bytes[^1] == 0xFF)
        {
            return bytes;
        }

        return bytes.Concat(new byte[] { 0xFF }).ToArray();
    }

    public static byte[] EncodeNibbles(int value, int nibbleCount)
    {
        if (nibbleCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(nibbleCount));
        }

        var nibbles = new byte[nibbleCount];
        for (var index = nibbleCount - 1; index >= 0; index--)
        {
            nibbles[index] = (byte)(value & 0x0F);
            value >>= 4;
        }

        return nibbles;
    }

    public static int DecodeNibbles(byte[] response, int startIndex, int nibbleCount)
    {
        if (response.Length < startIndex + nibbleCount)
        {
            return 0;
        }

        var value = 0;
        for (var index = 0; index < nibbleCount; index++)
        {
            value = (value << 4) | (response[startIndex + index] & 0x0F);
        }

        return value;
    }

    public static bool IsAck(byte[] packet)
    {
        return packet.Length >= 3 && (packet[1] & 0xF0) == 0x40;
    }

    public static bool IsCompletion(byte[] packet)
    {
        return packet.Length >= 3 && (packet[1] & 0xF0) == 0x50;
    }

    public static bool IsError(byte[] packet)
    {
        return packet.Length >= 3 && (packet[1] & 0xF0) == 0x60;
    }

    public static string ParseOnOff(byte[] response)
    {
        if (response.Length < 4)
        {
            return "Unknown";
        }

        return response[^2] switch
        {
            0x02 => "On",
            0x03 => "Off",
            _ => "Unknown"
        };
    }

    public static string ParseWBMode(byte[] response)
    {
        if (response.Length < 4)
        {
            return "Unknown";
        }

        return response[^2] switch
        {
            0x00 => "Auto",
            0x01 => "Indoor",
            0x02 => "Outdoor",
            0x03 => "One Push WB",
            0x04 => "ATW",
            0x05 => "Manual",
            0x06 => "Outdoor Auto",
            0x07 => "Sodium Vapor Lamp Auto",
            0x08 => "Sodium Vapor Lamp",
            0x09 => "Sodium Vapor Lamp Outdoor Auto",
            _ => "Unknown"
        };
    }

    public static string ParseAEMode(byte[] response)
    {
        if (response.Length < 4)
        {
            return "Unknown";
        }

        return response[^2] switch
        {
            0x00 => "Full Auto",
            0x03 => "Manual",
            0x0A => "Shutter Priority",
            0x0B => "Iris Priority",
            0x0D => "Bright",
            0x0E => "Gain Priority",
            _ => "Unknown"
        };
    }

    public Task<byte[]> PowerOnAsync() => SendCommandAsync("CAM_Power_On", BuildViscaCommand(0x81, 0x01, 0x04, 0x00, 0x02));

    public Task<byte[]> PowerOffAsync() => SendCommandAsync("CAM_Power_Off", BuildViscaCommand(0x81, 0x01, 0x04, 0x00, 0x03));

    public Task<byte[]> InterfaceClearAsync() => SendCommandAsync("CAM_IF_Clear", BuildViscaCommand(0x81, 0x01, 0x00, 0x01), waitForCompletion: false);

    public Task<byte[]> InterfaceClearBroadcastAsync() => SendCommandAsync("CAM_IF_Clear_Broadcast", BuildViscaCommand(0x88, 0x01, 0x00, 0x01), waitForCompletion: false);

    public Task<byte[]> AddressSetBroadcastAsync() => SendCommandAsync("CAM_Address_Set_Broadcast", BuildViscaCommand(0x88, 0x30, 0x01), waitForCompletion: false);

    public Task<byte[]> LensInitializeAsync() => SendCommandAsync("CAM_Lens_Initialize", BuildViscaCommand(0x81, 0x01, 0x04, 0x19, 0x01));

    public Task<byte[]> CameraResetAsync() => SendCommandAsync("CAM_Reset", BuildViscaCommand(0x81, 0x01, 0x04, 0x19, 0x03));

    public Task<byte[]> SetMuteAsync(bool enabled) => SendCommandAsync($"CAM_Mute_{OnOff(enabled)}", BuildViscaCommand(0x81, 0x01, 0x04, 0x75, enabled ? (byte)0x02 : (byte)0x03));

    public Task<byte[]> SetCameraIdAsync(int id)
    {
        var n = EncodeNibbles(Math.Clamp(id, 0, 0xFFFF), 4);
        return SendCommandAsync("CAM_ID_Write", BuildViscaCommand(0x81, 0x01, 0x04, 0x22, n[0], n[1], n[2], n[3]));
    }

    public Task<byte[]> SetRegisterValueAsync(string commandName, int register, int value)
    {
        var n = EncodeNibbles(Math.Clamp(value, 0, 0xFF), 2);
        return SendCommandAsync(
            commandName,
            BuildViscaCommand(0x81, 0x01, 0x04, 0x24, (byte)Math.Clamp(register, 0, 0x7F), n[0], n[1]));
    }

    public Task<byte[]> SetAPRAsync(bool enabled) =>
        SetRegisterValueAsync($"CAM_APR_{OnOff(enabled)}", 0x56, enabled ? 0x01 : 0x00);

    public Task<byte[]> ZoomStopAsync() => SendCommandAsync("CAM_Zoom_Stop", BuildViscaCommand(0x81, 0x01, 0x04, 0x07, 0x00));

    public Task<byte[]> ZoomTeleStandardAsync() => SendCommandAsync("CAM_Zoom_Tele_Standard", BuildViscaCommand(0x81, 0x01, 0x04, 0x07, 0x02));

    public Task<byte[]> ZoomWideStandardAsync() => SendCommandAsync("CAM_Zoom_Wide_Standard", BuildViscaCommand(0x81, 0x01, 0x04, 0x07, 0x03));

    public Task<byte[]> ZoomTeleVariableAsync(int speed)
    {
        var p = (byte)(0x20 | Math.Clamp(speed, 0, 7));
        return SendCommandAsync($"CAM_Zoom_Tele_Variable_{speed}", BuildViscaCommand(0x81, 0x01, 0x04, 0x07, p));
    }

    public Task<byte[]> ZoomWideVariableAsync(int speed)
    {
        var p = (byte)(0x30 | Math.Clamp(speed, 0, 7));
        return SendCommandAsync($"CAM_Zoom_Wide_Variable_{speed}", BuildViscaCommand(0x81, 0x01, 0x04, 0x07, p));
    }

    public Task<byte[]> SetZoomPositionPercentAsync(int percent)
    {
        var position = (int)Math.Round(Math.Clamp(percent, 0, 100) / 100.0 * 0x4000);
        var n = EncodeNibbles(position, 4);
        return SendCommandAsync($"CAM_Zoom_Direct_{percent}pct", BuildViscaCommand(0x81, 0x01, 0x04, 0x47, n[0], n[1], n[2], n[3]));
    }

    public Task<byte[]> SetDigitalZoomAsync(bool enabled) => SendCommandAsync($"CAM_Digital_Zoom_{OnOff(enabled)}", BuildViscaCommand(0x81, 0x01, 0x04, 0x06, enabled ? (byte)0x02 : (byte)0x03));

    public Task<byte[]> SetSuperResolutionZoomAsync() => SendCommandAsync("CAM_Super_Resolution_Zoom", BuildViscaCommand(0x81, 0x01, 0x04, 0x06, 0x04));

    public Task<byte[]> SetDigitalZoomModeAsync(string mode)
    {
        var separate = mode.Contains("Separate", StringComparison.OrdinalIgnoreCase);
        return SendCommandAsync($"CAM_Digital_Zoom_Mode_{mode}", BuildViscaCommand(0x81, 0x01, 0x04, 0x36, separate ? (byte)0x01 : (byte)0x00));
    }

    public Task<byte[]> SetStableZoomAsync(bool enabled) =>
        SetRegisterValueAsync($"CAM_Stable_Zoom_{OnOff(enabled)}", 0x53, enabled ? 0x01 : 0x00);

    public Task<byte[]> SetContinuousZoomPositionReplyAsync(bool enabled) => SendCommandAsync($"CAM_Zoom_Position_Reply_{OnOff(enabled)}", BuildViscaCommand(0x81, 0x01, 0x04, 0x69, enabled ? (byte)0x02 : (byte)0x03));

    public Task<byte[]> SetFocusAutoAsync() => SendCommandAsync("CAM_Focus_Auto", BuildViscaCommand(0x81, 0x01, 0x04, 0x38, 0x02));

    public Task<byte[]> SetFocusManualAsync() => SendCommandAsync("CAM_Focus_Manual", BuildViscaCommand(0x81, 0x01, 0x04, 0x38, 0x03));

    public Task<byte[]> FocusAutoManualToggleAsync() => SendCommandAsync("CAM_Focus_Auto_Manual_Toggle", BuildViscaCommand(0x81, 0x01, 0x04, 0x38, 0x10));

    public Task<byte[]> FocusStopAsync() => SendCommandAsync("CAM_Focus_Stop", BuildViscaCommand(0x81, 0x01, 0x04, 0x08, 0x00));

    public Task<byte[]> FocusFarStandardAsync() => SendCommandAsync("CAM_Focus_Far_Standard", BuildViscaCommand(0x81, 0x01, 0x04, 0x08, 0x02));

    public Task<byte[]> FocusNearStandardAsync() => SendCommandAsync("CAM_Focus_Near_Standard", BuildViscaCommand(0x81, 0x01, 0x04, 0x08, 0x03));

    public Task<byte[]> FocusFarVariableAsync(int speed)
    {
        var p = (byte)(0x20 | Math.Clamp(speed, 0, 7));
        return SendCommandAsync($"CAM_Focus_Far_Variable_{speed}", BuildViscaCommand(0x81, 0x01, 0x04, 0x08, p));
    }

    public Task<byte[]> FocusNearVariableAsync(int speed)
    {
        var p = (byte)(0x30 | Math.Clamp(speed, 0, 7));
        return SendCommandAsync($"CAM_Focus_Near_Variable_{speed}", BuildViscaCommand(0x81, 0x01, 0x04, 0x08, p));
    }

    public Task<byte[]> SetFocusPositionAsync(int value)
    {
        var n = EncodeNibbles(Math.Clamp(value, 0, 0xF000), 4);
        return SendCommandAsync($"CAM_Focus_Direct_{value}", BuildViscaCommand(0x81, 0x01, 0x04, 0x48, n[0], n[1], n[2], n[3]));
    }

    public Task<byte[]> OnePushFocusAsync() => SendCommandAsync("CAM_One_Push_Focus", BuildViscaCommand(0x81, 0x01, 0x04, 0x18, 0x01));

    public Task<byte[]> SetSpotFocusAsync(bool enabled) => SendCommandAsync($"CAM_Spot_Focus_{OnOff(enabled)}", BuildViscaCommand(0x81, 0x01, 0x05, 0x08, enabled ? (byte)0x02 : (byte)0x03));

    public Task<byte[]> SetSpotFocusPositionAsync(int x, int y)
    {
        var xx = EncodeNibbles(Math.Clamp(x, 0, 15), 2);
        var yy = EncodeNibbles(Math.Clamp(y, 0, 15), 2);
        return SendCommandAsync($"CAM_Spot_Focus_Position_{x}_{y}", BuildViscaCommand(0x81, 0x01, 0x05, 0x68, xx[0], xx[1], yy[0], yy[1]));
    }

    public Task<byte[]> SetAFSensitivityAsync(string mode)
    {
        var low = mode.Contains("Low", StringComparison.OrdinalIgnoreCase);
        return SendCommandAsync($"CAM_AF_Sensitivity_{mode}", BuildViscaCommand(0x81, 0x01, 0x04, 0x58, low ? (byte)0x03 : (byte)0x02));
    }

    public Task<byte[]> SetAFModeAsync(string mode)
    {
        var code = mode switch
        {
            "Interval" => (byte)0x01,
            "Zoom Trigger" => (byte)0x02,
            _ => (byte)0x00
        };
        return SendCommandAsync($"CAM_AF_Mode_{mode}", BuildViscaCommand(0x81, 0x01, 0x04, 0x57, code));
    }

    public Task<byte[]> SetFocusNearLimitAsync(int value)
    {
        var n = EncodeNibbles(Math.Clamp(value, 0x1000, 0xF000), 4);
        return SendCommandAsync($"CAM_Focus_Near_Limit_{value}", BuildViscaCommand(0x81, 0x01, 0x04, 0x28, n[0], n[1], n[2], n[3]));
    }

    public Task<byte[]> SetIRCorrectionAsync(bool irLight) => SendCommandAsync($"CAM_IR_Correction_{(irLight ? "IR_Light" : "Standard")}", BuildViscaCommand(0x81, 0x01, 0x04, 0x11, irLight ? (byte)0x01 : (byte)0x00));

    public Task<byte[]> SetWhiteBalanceModeAsync(string mode)
    {
        var code = mode switch
        {
            "Indoor" => (byte)0x01,
            "Outdoor" => (byte)0x02,
            "One Push WB" => (byte)0x03,
            "ATW" => (byte)0x04,
            "Manual" => (byte)0x05,
            "Outdoor Auto" => (byte)0x06,
            "Sodium Vapor Lamp Auto" => (byte)0x07,
            "Sodium Vapor Lamp" => (byte)0x08,
            "Sodium Vapor Lamp Outdoor Auto" => (byte)0x09,
            _ => (byte)0x00
        };
        return SendCommandAsync($"CAM_WB_{mode}", BuildViscaCommand(0x81, 0x01, 0x04, 0x35, code));
    }

    public Task<byte[]> OnePushWhiteBalanceAsync() => SendCommandAsync("CAM_One_Push_WB_Trigger", BuildViscaCommand(0x81, 0x01, 0x04, 0x10, 0x05));

    public Task<byte[]> SetRGainAsync(int value)
    {
        var n = EncodeNibbles(Math.Clamp(value, 0, 255), 2);
        return SendCommandAsync($"CAM_R_Gain_{value}", BuildViscaCommand(0x81, 0x01, 0x04, 0x43, 0x00, 0x00, n[0], n[1]));
    }

    public Task<byte[]> SetBGainAsync(int value)
    {
        var n = EncodeNibbles(Math.Clamp(value, 0, 255), 2);
        return SendCommandAsync($"CAM_B_Gain_{value}", BuildViscaCommand(0x81, 0x01, 0x04, 0x44, 0x00, 0x00, n[0], n[1]));
    }

    public Task<byte[]> SetAEModeAsync(string mode)
    {
        var code = mode switch
        {
            "Manual" => (byte)0x03,
            "Shutter Priority" => (byte)0x0A,
            "Iris Priority" => (byte)0x0B,
            "Bright" => (byte)0x0D,
            "Gain Priority" => (byte)0x0E,
            _ => (byte)0x00
        };
        return SendCommandAsync($"CAM_AE_{mode}", BuildViscaCommand(0x81, 0x01, 0x04, 0x39, code));
    }

    public Task<byte[]> SetShutterAsync(string value)
    {
        var code = value switch
        {
            "1/10000" => 0x21, "1/6000" => 0x20, "1/4000" => 0x1F, "1/3000" => 0x1E,
            "1/2000" => 0x1D, "1/1500" => 0x1C, "1/1000" => 0x1B, "1/725" => 0x1A,
            "1/500" => 0x19, "1/350" => 0x18, "1/250" => 0x17, "1/180" => 0x16,
            "1/125" => 0x15, "1/100" => 0x14, "1/90" => 0x13, "1/60" => 0x12,
            "1/50" => 0x11, "1/30" => 0x10, "1/20" => 0x0F, "1/15" => 0x0E,
            "1/10" => 0x0D, "1/8" => 0x0C, "1/6" => 0x0B, "1/4" => 0x0A,
            "1/3" => 0x09, "1/2" => 0x08, "2/3" => 0x07, "1/1" => 0x06,
            _ => throw new ArgumentException($"Unsupported shutter value: {value}", nameof(value))
        };
        var n = EncodeNibbles(code, 2);
        return SendCommandAsync($"CAM_Shutter_Direct_{value}", BuildViscaCommand(0x81, 0x01, 0x04, 0x4A, 0x00, 0x00, n[0], n[1]));
    }

    public Task<byte[]> SetShutterLimitAsync(bool maximum, string value)
    {
        var code = value switch
        {
            "1/10000" => 0x21,
            "1/1000" => 0x1B,
            "1/100" => 0x14,
            "1/60" => 0x12,
            "1/30" => 0x10,
            _ => throw new ArgumentException($"Unsupported shutter limit: {value}", nameof(value))
        };
        var n = EncodeNibbles(code, 2);
        return SendCommandAsync(
            maximum ? $"CAM_Max_Shutter_{value}" : $"CAM_Min_Shutter_{value}",
            BuildViscaCommand(0x81, 0x01, 0x05, 0x2A, maximum ? (byte)0x00 : (byte)0x01, n[0], n[1]));
    }

    public Task<byte[]> SetIrisAsync(string value)
    {
        var code = value switch
        {
            "F2.0" => 0x19, "F2.2" => 0x18, "F2.4" => 0x17, "F2.6" => 0x16,
            "F2.8" => 0x15, "F3.1" => 0x14, "F3.4" => 0x13, "F3.7" => 0x12,
            "F4" => 0x11, "F4.0" => 0x11, "F4.4" => 0x10, "F4.8" => 0x0F,
            "F5.2" => 0x0E, "F5.6" => 0x0D, "F6.2" => 0x0C, "F6.8" => 0x0B,
            "F7.3" => 0x0A, "F8" => 0x09, "F8.0" => 0x09, "F8.7" => 0x08,
            "F9.6" => 0x07, "F10" => 0x06, "F11" => 0x05, "CLOSE" => 0x00,
            _ => throw new ArgumentException($"Unsupported iris value: {value}", nameof(value))
        };
        var n = EncodeNibbles(code, 2);
        return SendCommandAsync($"CAM_Iris_Direct_{value}", BuildViscaCommand(0x81, 0x01, 0x04, 0x4B, 0x00, 0x00, n[0], n[1]));
    }

    public Task<byte[]> SetGainAsync(int db)
    {
        var normalizedDb = Math.Clamp((int)Math.Round(db / 3.0) * 3, 0, 48);
        var code = normalizedDb / 3 + 1;
        var n = EncodeNibbles(code, 2);
        return SendCommandAsync($"CAM_Gain_Direct_{normalizedDb}dB", BuildViscaCommand(0x81, 0x01, 0x04, 0x4C, 0x00, 0x00, n[0], n[1]));
    }

    public Task<byte[]> SetGainLimitAsync(int db)
    {
        var normalizedDb = Math.Clamp((int)Math.Round(db / 3.0) * 3, 9, 36);
        var code = (byte)(normalizedDb / 3 + 1);
        return SendCommandAsync($"CAM_Gain_Limit_{normalizedDb}dB", BuildViscaCommand(0x81, 0x01, 0x04, 0x2C, code));
    }

    public Task<byte[]> SetBrightLevelAsync(int percent)
    {
        var position = (int)Math.Round(Math.Clamp(percent, 0, 100) / 100.0 * 0x29);
        var n = EncodeNibbles(position, 2);
        return SendCommandAsync($"CAM_Bright_Direct_{percent}pct", BuildViscaCommand(0x81, 0x01, 0x04, 0x4D, 0x00, 0x00, n[0], n[1]));
    }

    public Task<byte[]> SetExposureCompensationFromDbAsync(double db)
    {
        // Extended direct form maps -10.5..+10.5 dB to 00h..FFh for a continuous UI.
        var mapped = (int)Math.Round((Math.Clamp(db, -10.5, 10.5) + 10.5) / 21.0 * 0xFF);
        var n = EncodeNibbles(mapped, 2);
        return SendCommandAsync($"CAM_Exposure_Comp_{db:0.0}dB", BuildViscaCommand(0x81, 0x01, 0x04, 0x1F, 0x4E, 0x00, 0x00, n[0], n[1]));
    }

    public Task<byte[]> SetBacklightCompensationAsync(bool enabled) => SendCommandAsync($"CAM_Backlight_{OnOff(enabled)}", BuildViscaCommand(0x81, 0x01, 0x04, 0x33, enabled ? (byte)0x02 : (byte)0x03));

    public Task<byte[]> SetSpotExposureAsync(bool enabled) => SendCommandAsync($"CAM_Spot_AE_{OnOff(enabled)}", BuildViscaCommand(0x81, 0x01, 0x04, 0x59, enabled ? (byte)0x02 : (byte)0x03));

    public Task<byte[]> SetSlowShutterAsync(bool enabled) => SendCommandAsync($"CAM_Slow_Shutter_{OnOff(enabled)}", BuildViscaCommand(0x81, 0x01, 0x04, 0x5A, enabled ? (byte)0x02 : (byte)0x03));

    public Task<byte[]> SetAEResponseAsync(int value) => SendCommandAsync($"CAM_AE_Response_{value}", BuildViscaCommand(0x81, 0x01, 0x04, 0x5D, (byte)Math.Clamp(value, 1, 0x30)));

    public Task<byte[]> SetVisibilityEnhancerAsync(bool enabled) => SendCommandAsync($"CAM_Visibility_Enhancer_{OnOff(enabled)}", BuildViscaCommand(0x81, 0x01, 0x04, 0x3D, enabled ? (byte)0x06 : (byte)0x03));

    public Task<byte[]> SetDefogAsync(string level)
    {
        if (level.Equals("Off", StringComparison.OrdinalIgnoreCase))
        {
            return SendCommandAsync("CAM_Defog_Off", BuildViscaCommand(0x81, 0x01, 0x04, 0x37, 0x03, 0x00));
        }

        var p = level switch
        {
            "Low" => (byte)0x01,
            "High" => (byte)0x03,
            _ => (byte)0x02
        };
        return SendCommandAsync($"CAM_Defog_{level}", BuildViscaCommand(0x81, 0x01, 0x04, 0x37, 0x02, p));
    }

    public Task<byte[]> SetHlcAsync(bool enabled, bool maskEnabled) => SendCommandAsync($"CAM_HLC_{OnOff(enabled)}", BuildViscaCommand(0x81, 0x01, 0x04, 0x14, enabled ? (byte)0x01 : (byte)0x00, maskEnabled ? (byte)0x01 : (byte)0x00));

    public Task<byte[]> SetHighResolutionAsync(bool enabled) => SendCommandAsync($"CAM_High_Resolution_{OnOff(enabled)}", BuildViscaCommand(0x81, 0x01, 0x04, 0x52, enabled ? (byte)0x02 : (byte)0x03));

    public Task<byte[]> SetApertureLevelAsync(int value)
    {
        var n = EncodeNibbles(Math.Clamp(value, 0, 15), 2);
        return SendCommandAsync($"CAM_Aperture_Level_{value}", BuildViscaCommand(0x81, 0x01, 0x04, 0x42, 0x00, 0x00, n[0], n[1]));
    }

    public Task<byte[]> SetApertureModeAsync(string mode)
    {
        var manual = mode.Contains("Manual", StringComparison.OrdinalIgnoreCase);
        return SendCommandAsync($"CAM_Aperture_Mode_{mode}", BuildViscaCommand(0x81, 0x01, 0x05, 0x42, 0x01, manual ? (byte)0x01 : (byte)0x00));
    }

    public Task<byte[]> SetNoiseReductionAsync(string level)
    {
        var code = level switch
        {
            "Level 1" => (byte)0x01,
            "Level 2" => (byte)0x02,
            "Level 3" => (byte)0x03,
            "Level 4" => (byte)0x04,
            "Level 5" => (byte)0x05,
            _ => (byte)0x00
        };
        return SendCommandAsync($"CAM_Noise_Reduction_{level}", BuildViscaCommand(0x81, 0x01, 0x04, 0x53, code));
    }

    public Task<byte[]> Set2D3DNoiseReductionAsync(int level2d, int level3d) => SendCommandAsync($"CAM_2D3D_NR_{level2d}_{level3d}", BuildViscaCommand(0x81, 0x01, 0x05, 0x53, (byte)Math.Clamp(level2d, 0, 5), (byte)Math.Clamp(level3d, 0, 5)));

    public Task<byte[]> SetImageStabilizerAsync(bool enabled) => SendCommandAsync($"CAM_Image_Stabilizer_{OnOff(enabled)}", BuildViscaCommand(0x81, 0x01, 0x04, 0x34, enabled ? (byte)0x02 : (byte)0x03));

    public Task<byte[]> SetGammaAsync(string mode)
    {
        var code = mode switch
        {
            "Straight" => (byte)0x01,
            "512 Pattern" => (byte)0x02,
            _ => (byte)0x00
        };
        return SendCommandAsync($"CAM_Gamma_{mode}", BuildViscaCommand(0x81, 0x01, 0x04, 0x5B, code));
    }

    public Task<byte[]> SetGammaOffsetAsync(int value)
    {
        var magnitude = Math.Clamp(Math.Abs(value), 0, 0x40);
        var n = EncodeNibbles(magnitude, 2);
        return SendCommandAsync(
            $"CAM_Gamma_Offset_{value}",
            BuildViscaCommand(0x81, 0x01, 0x04, 0x1E, 0x00, 0x00, 0x00, value < 0 ? (byte)0x01 : (byte)0x00, n[0], n[1]));
    }

    public Task<byte[]> SetChromaSuppressAsync(string level)
    {
        var code = level switch
        {
            "Low" => (byte)0x01,
            "Mid" => (byte)0x02,
            "High" => (byte)0x03,
            _ => (byte)0x00
        };
        return SendCommandAsync($"CAM_Chroma_Suppress_{level}", BuildViscaCommand(0x81, 0x01, 0x04, 0x5F, code));
    }

    public Task<byte[]> SetHighSensitivityAsync(bool enabled) => SendCommandAsync($"CAM_High_Sensitivity_{OnOff(enabled)}", BuildViscaCommand(0x81, 0x01, 0x04, 0x5E, enabled ? (byte)0x02 : (byte)0x03));

    public Task<byte[]> SetLRReverseAsync(bool enabled) => SendCommandAsync($"CAM_LR_Reverse_{OnOff(enabled)}", BuildViscaCommand(0x81, 0x01, 0x04, 0x61, enabled ? (byte)0x02 : (byte)0x03));

    public Task<byte[]> SetFreezeAsync(bool enabled) => SendCommandAsync($"CAM_Freeze_{OnOff(enabled)}", BuildViscaCommand(0x81, 0x01, 0x04, 0x62, enabled ? (byte)0x02 : (byte)0x03));

    public Task<byte[]> SetBlackWhiteAsync(bool enabled) => SendCommandAsync($"CAM_BlackWhite_{OnOff(enabled)}", BuildViscaCommand(0x81, 0x01, 0x04, 0x63, enabled ? (byte)0x04 : (byte)0x00));

    public Task<byte[]> SetPictureFlipAsync(bool enabled) => SendCommandAsync($"CAM_Picture_Flip_{OnOff(enabled)}", BuildViscaCommand(0x81, 0x01, 0x04, 0x66, enabled ? (byte)0x02 : (byte)0x03));

    public Task<byte[]> SetExtendedColorGainAsync(int percent)
    {
        var mapped = (int)Math.Round(Math.Clamp(percent, 0, 200) / 200.0 * 0xFF);
        var n = EncodeNibbles(mapped, 2);
        return SendCommandAsync($"CAM_Ext_Color_Gain_{percent}", BuildViscaCommand(0x81, 0x01, 0x04, 0x1F, 0x49, 0x00, 0x00, n[0], n[1]));
    }

    public Task<byte[]> SetExtendedColorHueAsync(double degree)
    {
        var mapped = (int)Math.Round((Math.Clamp(degree, -14, 14) + 14) / 28.0 * 0xFF);
        var n = EncodeNibbles(mapped, 2);
        return SendCommandAsync($"CAM_Ext_Color_Hue_{degree:0.0}", BuildViscaCommand(0x81, 0x01, 0x04, 0x1F, 0x4F, 0x00, 0x00, n[0], n[1]));
    }

    public Task<byte[]> SetICRAsync(bool enabled) => SendCommandAsync($"CAM_ICR_{OnOff(enabled)}", BuildViscaCommand(0x81, 0x01, 0x04, 0x01, enabled ? (byte)0x02 : (byte)0x03));

    public Task<byte[]> SetAutoICRAsync(bool enabled) => SendCommandAsync($"CAM_Auto_ICR_{OnOff(enabled)}", BuildViscaCommand(0x81, 0x01, 0x04, 0x51, enabled ? (byte)0x02 : (byte)0x03));

    public Task<byte[]> SetAutoICRThresholdAsync(int value)
    {
        var n = EncodeNibbles(Math.Clamp(value, 0, 255), 2);
        return SendCommandAsync($"CAM_Auto_ICR_Threshold_{value}", BuildViscaCommand(0x81, 0x01, 0x04, 0x1F, 0x21, 0x00, 0x00, n[0], n[1]));
    }

    public async Task<byte[]> SetVisibleModeAsync() => await SetICRAsync(false);

    public async Task<byte[]> SetIR870ModeAsync()
    {
        await SetICRAsync(true);
        return await SetIRCorrectionAsync(true);
    }

    public async Task<byte[]> SetIR950ModeAsync()
    {
        await SetICRAsync(true);
        return await SetIRCorrectionAsync(true);
    }

    public Task<byte[]> SavePresetAsync(int number)
    {
        var p = (byte)Math.Clamp(number - 1, 0, 0x63);
        return SendCommandAsync($"CAM_Memory_Set_{number}", BuildViscaCommand(0x81, 0x01, 0x04, 0x3F, 0x01, p));
    }

    public Task<byte[]> RecallPresetAsync(int number)
    {
        var p = (byte)Math.Clamp(number - 1, 0, 0x63);
        return SendCommandAsync($"CAM_Memory_Recall_{number}", BuildViscaCommand(0x81, 0x01, 0x04, 0x3F, 0x02, p));
    }

    public Task<byte[]> ResetPresetAsync(int number)
    {
        var p = (byte)Math.Clamp(number - 1, 0, 0x63);
        return SendCommandAsync($"CAM_Memory_Reset_{number}", BuildViscaCommand(0x81, 0x01, 0x04, 0x3F, 0x00, p));
    }

    public Task<byte[]> SaveCustomPresetAsync() =>
        SendCommandAsync("CAM_Custom_Set", BuildViscaCommand(0x81, 0x01, 0x04, 0x3F, 0x01, 0x7F));

    public Task<byte[]> RecallCustomPresetAsync() =>
        SendCommandAsync("CAM_Custom_Recall", BuildViscaCommand(0x81, 0x01, 0x04, 0x3F, 0x02, 0x7F));

    public Task<byte[]> WriteUserMemoryAsync(int address, int value)
    {
        var n = EncodeNibbles(Math.Clamp(value, 0, 0xFFFF), 4);
        return SendCommandAsync(
            $"CAM_MemSave_Write_{address:X1}_{value:X4}",
            BuildViscaCommand(0x81, 0x01, 0x04, 0x23, (byte)Math.Clamp(address, 0, 7), n[0], n[1], n[2], n[3]));
    }

    public Task<byte[]> ReadUserMemoryAsync(int address) =>
        SendInquiryAsync("CAM_MemSave_Inquiry", BuildViscaCommand(0x81, 0x09, 0x04, 0x23, (byte)Math.Clamp(address, 0, 7)));

    public Task<byte[]> SetCameraBaudRateAsync(string baudRate)
    {
        var code = baudRate switch
        {
            "19200" => 0x01,
            "38400" => 0x02,
            "57600" => 0x03,
            "115200" => 0x04,
            _ => 0x00
        };
        return SetRegisterValueAsync($"CAM_Baud_Rate_{baudRate}", 0x00, code);
    }

    public Task<byte[]> SetMonitoringModeAsync(string mode)
    {
        var code = mode switch
        {
            "QFHD 25p" => 0x1E,
            "QFHD 23.98p" => 0x20,
            "FHD 59.94p" => 0x13,
            "FHD 50p" => 0x14,
            "FHD 59.94i" => 0x01,
            "FHD 50i" => 0x04,
            "FHD 29.97p" => 0x06,
            "FHD 25p" => 0x08,
            "FHD 23.98p" => 0x1F,
            "HD 59.94p" => 0x09,
            "HD 50p" => 0x0C,
            _ => 0x1D
        };
        return SetRegisterValueAsync($"CAM_Monitoring_Mode_{mode}", 0x72, code);
    }

    public Task<byte[]> SetZoomLimitPercentAsync(bool wideLimit, int percent)
    {
        var value = (int)Math.Round(Math.Clamp(percent, 0, 100) / 100.0 * 0xFF);
        return SetRegisterValueAsync(wideLimit ? "CAM_Zoom_Wide_Limit" : "CAM_Zoom_Tele_Limit", wideLimit ? 0x50 : 0x51, value);
    }

    public Task<byte[]> SetDigitalZoomMaxPercentAsync(int percent)
    {
        var value = (int)Math.Round(Math.Clamp(percent, 0, 100) / 100.0 * 0xEB);
        return SetRegisterValueAsync("CAM_Digital_Zoom_Max", 0x52, value);
    }

    public Task<byte[]> SetFocusOffsetPercentAsync(int percent)
    {
        var value = (int)Math.Round(Math.Clamp(percent, 0, 100) / 100.0 * 0xFF);
        return SetRegisterValueAsync("CAM_Focus_Offset", 0x55, value);
    }

    public Task<byte[]> SetExtendedModeAsync(bool enabled) =>
        SetRegisterValueAsync($"CAM_Extended_Mode_{OnOff(enabled)}", 0x5F, enabled ? 0x0F : 0x00);

    public Task<byte[]> PowerInquiryAsync(int timeoutMs = 1000) => SendInquiryAsync("CAM_Power_Inquiry", BuildViscaCommand(0x81, 0x09, 0x04, 0x00), timeoutMs);

    public Task<byte[]> ZoomPositionInquiryAsync() => SendInquiryAsync("CAM_Zoom_Position_Inquiry", BuildViscaCommand(0x81, 0x09, 0x04, 0x47));

    public Task<byte[]> FocusPositionInquiryAsync() => SendInquiryAsync("CAM_Focus_Position_Inquiry", BuildViscaCommand(0x81, 0x09, 0x04, 0x48));

    public Task<byte[]> WBModeInquiryAsync() => SendInquiryAsync("CAM_WB_Mode_Inquiry", BuildViscaCommand(0x81, 0x09, 0x04, 0x35));

    public Task<byte[]> AEModeInquiryAsync() => SendInquiryAsync("CAM_AE_Mode_Inquiry", BuildViscaCommand(0x81, 0x09, 0x04, 0x39));

    public Task<byte[]> ICRModeInquiryAsync() => SendInquiryAsync("CAM_ICR_Mode_Inquiry", BuildViscaCommand(0x81, 0x09, 0x04, 0x01));

    public Task<byte[]> AutoICRModeInquiryAsync() => SendInquiryAsync("CAM_Auto_ICR_Mode_Inquiry", BuildViscaCommand(0x81, 0x09, 0x04, 0x51));

    public Task<byte[]> LRReverseInquiryAsync() => SendInquiryAsync("CAM_LR_Reverse_Inquiry", BuildViscaCommand(0x81, 0x09, 0x04, 0x61));

    public Task<byte[]> FreezeInquiryAsync() => SendInquiryAsync("CAM_Freeze_Inquiry", BuildViscaCommand(0x81, 0x09, 0x04, 0x62));

    public Task<byte[]> PictureEffectInquiryAsync() => SendInquiryAsync("CAM_Picture_Effect_Inquiry", BuildViscaCommand(0x81, 0x09, 0x04, 0x63));

    public Task<byte[]> TemperatureInquiryAsync() => SendInquiryAsync("CAM_Temperature_Inquiry", BuildViscaCommand(0x81, 0x09, 0x04, 0x68));

    private static string OnOff(bool enabled)
    {
        return enabled ? "ON" : "OFF";
    }

    public void Dispose()
    {
        Disconnect();
        _commandLock.Dispose();
    }
}
