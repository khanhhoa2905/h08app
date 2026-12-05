namespace H08Multispectral;

public sealed class CommunicationTrafficEventArgs : EventArgs
{
    public CommunicationTrafficEventArgs(string device, string direction, string command, string payload)
    {
        Device = device;
        Direction = direction;
        Command = command;
        Payload = payload;
    }

    public string Device { get; }

    public string Direction { get; }

    public string Command { get; }

    public string Payload { get; }
}

public sealed class CommandLogEntry
{
    public DateTime Timestamp { get; init; } = DateTime.Now;

    public string TimeText => Timestamp.ToString("HH:mm:ss.fff");

    public string Device { get; init; } = string.Empty;

    public string Direction { get; init; } = string.Empty;

    public string Command { get; init; } = string.Empty;

    public string Payload { get; init; } = string.Empty;
}

public sealed class DiagnosticItem
{
    public string Status { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;

    public string Details { get; init; } = string.Empty;
}
