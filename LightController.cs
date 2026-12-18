using System.IO.Ports;
using System.Text;

namespace H08Multispectral;

public sealed class LightController : IDisposable
{
    private SerialPort? _serialPort;
    private readonly StringBuilder _receiveBuffer = new();
    private volatile bool _identified;
    private volatile bool _lightConfirmationPending;
    private volatile bool _hasConfirmedLightState;
    private string? _confirmedLightId;
    private volatile bool _motorConfirmationPending;
    private volatile bool _hasConfirmedMotorState;
    private volatile bool _confirmedMotorOn;
    public bool LightConfirmationPending => _lightConfirmationPending;
    public string? ConfirmedLightId => Volatile.Read(ref _confirmedLightId);
    public bool HasConfirmedLightState => _hasConfirmedLightState;
    public bool MotorConfirmationPending => _motorConfirmationPending;
    public bool HasConfirmedMotorState => _hasConfirmedMotorState;
    public bool ConfirmedMotorOn => _confirmedMotorOn;

    public bool IsConnected => _serialPort?.IsOpen == true;

    public string PortName => _serialPort?.PortName ?? string.Empty;

    public string LastCommand { get; private set; } = string.Empty;

    public string? ActiveLightId { get; private set; }

    public event EventHandler<CommunicationTrafficEventArgs>? TrafficObserved;

    public string[] GetAvailablePorts()
    {
        return SerialPort.GetPortNames().OrderBy(port => port).ToArray();
    }

    public void Connect(string portName, int baudRate)
    {
        if (string.IsNullOrWhiteSpace(portName))
        {
            throw new ArgumentException("COM port khong hop le.", nameof(portName));
        }

        Disconnect();

        _serialPort = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.One)
        {
            NewLine = "\n",
            ReadTimeout = 1000,
            WriteTimeout = 1000
        };

        _serialPort.DataReceived += SerialPort_DataReceived;
        _serialPort.Open();
        _identified = false;
        _receiveBuffer.Clear();
        ActiveLightId = null;
        _lightConfirmationPending = false;
        _hasConfirmedLightState = false;
        _confirmedLightId = null;
        _motorConfirmationPending = false;
        _hasConfirmedMotorState = false;
        _confirmedMotorOn = false;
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
            _serialPort.DataReceived -= SerialPort_DataReceived;
            _serialPort.Dispose();
            _serialPort = null;
            _receiveBuffer.Clear();
            ActiveLightId = null;
            _hasConfirmedLightState = false;
            _lightConfirmationPending = false;
            _confirmedLightId = null;
            _motorConfirmationPending = false;
            _hasConfirmedMotorState = false;
            _confirmedMotorOn = false;
        }
    }

    public void SendCommand(string command)
    {
        if (!IsConnected)
        {
            throw new InvalidOperationException("Chua ket noi Serial.");
        }

        if (string.IsNullOrWhiteSpace(command))
        {
            throw new ArgumentException("Lenh Serial rong.", nameof(command));
        }

        LastCommand = command;
        if (command.StartsWith("LED,", StringComparison.Ordinal)) _lightConfirmationPending = true;
        else if (command.StartsWith("MOTOR,", StringComparison.Ordinal)) _motorConfirmationPending = true;
        try { _serialPort!.WriteLine(command); }
        catch
        {
            if (command.StartsWith("LED,", StringComparison.Ordinal))
            { _lightConfirmationPending = false; _hasConfirmedLightState = false; }
            else if (command.StartsWith("MOTOR,", StringComparison.Ordinal))
            { _motorConfirmationPending = false; _hasConfirmedMotorState = false; }
            throw;
        }
        TrafficObserved?.Invoke(this, new CommunicationTrafficEventArgs("Controller", "TX", command, command));
    }

    public async Task<bool> IdentifyAsync(CancellationToken cancellationToken)
    {
        // A blank line terminates any partial input left by a failed VISCA probe.
        // PING does not change light or motor outputs.
        SendCommand("\nPING");
        for (var attempt = 0; attempt < 15; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_identified) return true;
            await Task.Delay(100, cancellationToken);
        }
        return _identified;
    }

    public void TurnOn(string lightId)
    {
        if (!string.IsNullOrWhiteSpace(ActiveLightId) &&
            !string.Equals(ActiveLightId, lightId, StringComparison.OrdinalIgnoreCase))
        {
            SendCommand($"LED,{ActiveLightId},OFF");
            ActiveLightId = null;
        }

        SendCommand($"LED,{lightId},ON");
        ActiveLightId = lightId;
    }

    public void TurnOff(string lightId)
    {
        SendCommand($"LED,{lightId},OFF");
        if (string.Equals(ActiveLightId, lightId, StringComparison.OrdinalIgnoreCase))
        {
            ActiveLightId = null;
        }
    }

    public void TurnOffAll()
    {
        SendCommand("LED,ALL,OFF");
        ActiveLightId = null;
    }

    public void Dispose()
    {
        Disconnect();
    }

    public async Task<bool> WaitForLightConfirmationAsync(string expectedLightId, int timeoutMs = 900, CancellationToken cancellationToken = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_lightConfirmationPending &&
                _hasConfirmedLightState &&
                string.Equals(ConfirmedLightId, expectedLightId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            await Task.Delay(25, cancellationToken);
        }
        return false;
    }

    internal void ObserveLightResponse(string response)
    {
        var parts = response.Split(',');
        if (parts.Length == 4 && parts[0] == "OK" && parts[1] == "LED")
        {
            if (parts[3] == "ON") { Volatile.Write(ref _confirmedLightId, parts[2]); _hasConfirmedLightState = true; }
            else if (parts[3] == "OFF" && (parts[2] == "ALL" || ConfirmedLightId == parts[2]))
            { Volatile.Write(ref _confirmedLightId, null); _hasConfirmedLightState = true; }
            if (LastCommand == $"LED,{parts[2]},{parts[3]}") _lightConfirmationPending = false;
        }
        else if (parts.Length == 3 && parts[0] == "OK" && parts[1] == "MOTOR")
        {
            _confirmedMotorOn = string.Equals(parts[2], "ON", StringComparison.OrdinalIgnoreCase);
            _hasConfirmedMotorState = true;
            if (string.Equals(LastCommand, $"MOTOR,{parts[2]}", StringComparison.OrdinalIgnoreCase))
            {
                _motorConfirmationPending = false;
            }
        }
        else if (response is "OK:ON" or "OK:OFF" or "OK:ALL_OFF")
        {
            var command = LastCommand.Split(',');
            if (command.Length == 3 && command[0] == "LED")
            {
                _hasConfirmedLightState = true;
                Volatile.Write(ref _confirmedLightId, response == "OK:ON" ? command[1] : null);
                _lightConfirmationPending = false;
            }
        }
    }

    private void SerialPort_DataReceived(object sender, SerialDataReceivedEventArgs e)
    {
        if (sender is not SerialPort port || !port.IsOpen)
        {
            return;
        }

        try
        {
            var chunk = port.ReadExisting();
            if (string.IsNullOrEmpty(chunk))
            {
                return;
            }

            var responses = new List<string>();
            lock (_receiveBuffer)
            {
                _receiveBuffer.Append(chunk);
                while (true)
                {
                    var buffered = _receiveBuffer.ToString();
                    var newlineIndex = buffered.IndexOf('\n');
                    if (newlineIndex < 0)
                    {
                        break;
                    }

                    var response = buffered[..newlineIndex].Trim('\r', '\n', ' ');
                    _receiveBuffer.Remove(0, newlineIndex + 1);
                    if (!string.IsNullOrWhiteSpace(response))
                    {
                        responses.Add(response);
                    }
                }
            }

            foreach (var response in responses)
            {
                ObserveLightResponse(response);
                if (response is "OK,PONG" or "OK,H08_CONTROLLER_READY" or "OK,H08_CONTROLLER")
                    _identified = true;
                TrafficObserved?.Invoke(this, new CommunicationTrafficEventArgs("Controller", "RX", LastCommand, response));
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException)
        {
            TrafficObserved?.Invoke(this, new CommunicationTrafficEventArgs("Controller", "ERR", LastCommand, ex.Message));
        }
    }
}
