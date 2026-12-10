namespace FX3UMonitor.Plc;

/// <summary>
/// FX3U PLC 通訊傳輸抽象介面，支援真實 Serial Port 與離線模擬器無縫切換。
/// </summary>
public interface IFx3uPlcTransport : IDisposable
{
    bool IsConnected { get; }
    string ConnectionLabel { get; }

    event Action<string, string>? CommunicationLogged;

    Task<bool[]> ReadXAsync(CancellationToken cancellationToken = default);
    Task<bool[]> ReadYAsync(CancellationToken cancellationToken = default);
    Task ForceYAsync(int index, bool turnOn, CancellationToken cancellationToken = default);
}
