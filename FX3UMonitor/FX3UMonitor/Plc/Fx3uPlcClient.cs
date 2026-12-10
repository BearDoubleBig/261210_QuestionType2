using System.IO.Ports;
using System.Text;

namespace FX3UMonitor.Plc;

/// <summary>
/// 三菱 PLC FX3U Serial Port 通訊類別（9600, 7, Even, 1）。
/// 封裝讀取 X0~X17、讀取 Y0~Y17 及強制 Y0~Y17 ON/OFF 指令與回應解析。
/// </summary>
public sealed class Fx3uPlcClient : IFx3uPlcTransport
{
    public const byte Stx = 0x02;
    public const byte Etx = 0x03;
    public const byte Ack = 0x06;
    public const byte Nak = 0x15;

    public const int DefaultBaudRate = 9600;
    public const int DefaultDataBits = 7;
    public const Parity DefaultParity = Parity.Even;
    public const StopBits DefaultStopBits = StopBits.One;

    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private SerialPort? _serialPort;
    private bool _disposed;

    /// <summary>
    /// 讀寫逾時時間（毫秒），預設 1000ms。
    /// </summary>
    public int TimeoutMs { get; set; } = 1000;

    /// <summary>
    /// 是否驗證 PLC 回傳封包的 Checksum，預設為 true。
    /// </summary>
    public bool ValidateChecksum { get; set; } = true;

    /// <summary>
    /// 目前連接的 COM Port 名稱。
    /// </summary>
    public string? PortName => _serialPort?.PortName;

    /// <summary>
    /// 是否已建立 Serial Port 連線。
    /// </summary>
    public bool IsConnected => _serialPort is { IsOpen: true };

    /// <summary>
    /// 連線狀態顯示標籤。
    /// </summary>
    public string ConnectionLabel => IsConnected ? $"實體 PLC ({PortName})" : "未連線";

    /// <summary>
    /// 通訊封包紀錄事件（方向、訊息內容）。
    /// </summary>
    public event Action<string, string>? CommunicationLogged;

    /// <summary>
    /// 取得目前系統可用的 COM Port 清單。
    /// </summary>
    public static string[] GetAvailablePorts()
    {
        return SerialPort.GetPortNames()
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    /// 取得八進位接點名稱（例如 index 0~7 → Y0~Y7，index 8~15 → Y10~Y17）。
    /// </summary>
    public static string GetOctalPointName(string prefix, int index)
    {
        if (index is < 0 or > 15)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, "接點索引必須介於 0 到 15 之間。");
        }

        int octal = (index < 8) ? index : (10 + (index - 8));
        return $"{prefix}{octal}";
    }

    /// <summary>
    /// 開啟 Serial Port 連接三菱 PLC FX3U（9600, 7, Even, 1）。
    /// </summary>
    public void Connect(string portName)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (string.IsNullOrWhiteSpace(portName))
        {
            throw new ArgumentException("請指定有效的 COM Port 名稱。", nameof(portName));
        }

        Disconnect();

        var port = new SerialPort(portName.Trim(), DefaultBaudRate, DefaultParity, DefaultDataBits, DefaultStopBits)
        {
            ReadTimeout = TimeoutMs,
            WriteTimeout = TimeoutMs,
            Handshake = Handshake.None,
            Encoding = Encoding.ASCII
        };

        port.Open();
        port.DiscardInBuffer();
        port.DiscardOutBuffer();
        _serialPort = port;

        Log("SYS", $"已連線至 {port.PortName} (9600, 7, Even, 1)");
    }

    /// <summary>
    /// 中斷 Serial Port 連線。
    /// </summary>
    public void Disconnect()
    {
        if (_serialPort is null)
        {
            return;
        }

        string name = _serialPort.PortName;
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

        Log("SYS", $"已中斷 {name} 連線");
    }

    /// <summary>
    /// 讀取 Y0~Y7 與 Y10~Y17 狀態（共 16 點）。
    /// 回傳陣列索引 0~7 對應 Y0~Y7，索引 8~15 對應 Y10~Y17。
    /// </summary>
    public async Task<bool[]> ReadYAsync(CancellationToken cancellationToken = default)
    {
        byte[] command = BuildReadYCommand();
        byte[] response = await SendReadCommandAsync(command, cancellationToken).ConfigureAwait(false);
        return ParseIoResponse(response, ValidateChecksum);
    }

    /// <summary>
    /// 讀取 X0~X7 與 X10~X17 狀態（共 16 點）。
    /// 回傳陣列索引 0~7 對應 X0~X7，索引 8~15 對應 X10~X17。
    /// </summary>
    public async Task<bool[]> ReadXAsync(CancellationToken cancellationToken = default)
    {
        byte[] command = BuildReadXCommand();
        byte[] response = await SendReadCommandAsync(command, cancellationToken).ConfigureAwait(false);
        return ParseIoResponse(response, ValidateChecksum);
    }

    /// <summary>
    /// 強制設定指定 Y 接點為 ON 或 OFF。
    /// index 0~7 對應 Y0~Y7，index 8~15 對應 Y10~Y17。
    /// </summary>
    public async Task ForceYAsync(int index, bool turnOn, CancellationToken cancellationToken = default)
    {
        byte[] command = BuildForceYCommand(index, turnOn);
        await SendForceCommandAsync(command, GetOctalPointName("Y", index), turnOn, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 建立「讀取 Y0~Y17」指令封包：02 30 30 30 41 30 30 32 03 36 36
    /// </summary>
    public static byte[] BuildReadYCommand()
    {
        return BuildFrame("000A002");
    }

    /// <summary>
    /// 建立「讀取 X0~X17」指令封包：02 30 30 30 38 30 30 32 03 35 44
    /// </summary>
    public static byte[] BuildReadXCommand()
    {
        return BuildFrame("0008002");
    }

    /// <summary>
    /// 建立「強制 Y 接點 ON/OFF」指令封包。
    /// index 0~7 對應 Y0~Y7；index 8~15 對應 Y10~Y17。
    /// </summary>
    public static byte[] BuildForceYCommand(int index, bool turnOn)
    {
        if (index is < 0 or > 15)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, "Y 接點索引必須介於 0 到 15 之間（對應 Y0~Y7、Y10~Y17）。");
        }

        char cmdChar = turnOn ? '7' : '8';
        string payload = $"{cmdChar}0{index:X}05";
        return BuildFrame(payload);
    }

    /// <summary>
    /// 組合 FX3U 協定封包：<STX> + ASCII Payload + <ETX> + 2 碼大寫 ASCII Checksum。
    /// </summary>
    public static byte[] BuildFrame(string asciiPayload)
    {
        if (string.IsNullOrEmpty(asciiPayload))
        {
            throw new ArgumentException("封包內容不可為空。", nameof(asciiPayload));
        }

        byte[] payloadBytes = Encoding.ASCII.GetBytes(asciiPayload);
        byte[] frame = new byte[1 + payloadBytes.Length + 1 + 2];

        frame[0] = Stx;
        Buffer.BlockCopy(payloadBytes, 0, frame, 1, payloadBytes.Length);
        int etxIndex = 1 + payloadBytes.Length;
        frame[etxIndex] = Etx;

        (byte csHigh, byte csLow) = ComputeChecksumAscii(frame.AsSpan(1, payloadBytes.Length + 1));
        frame[etxIndex + 1] = csHigh;
        frame[etxIndex + 2] = csLow;

        return frame;
    }

    /// <summary>
    /// 解析讀取 X0~X17 或 Y0~Y17 的 PLC 回傳封包（8 Bytes：STX + 4 ASCII + ETX + 2 Checksum）。
    /// 回傳 bool[16]：索引 0~7 對應 0~7，索引 8~15 對應 10~17。
    /// </summary>
    public static bool[] ParseIoResponse(byte[] frame, bool validateChecksum = true)
    {
        ArgumentNullException.ThrowIfNull(frame);

        if (frame.Length != 8)
        {
            throw new FormatException($"PLC 回傳封包長度錯誤：預期 8 Bytes，實際收到 {frame.Length} Bytes ({FormatHex(frame)})。");
        }

        if (frame[0] != Stx || frame[5] != Etx)
        {
            throw new FormatException($"PLC 回傳封包起訖碼錯誤：{FormatHex(frame)}。");
        }

        if (validateChecksum)
        {
            (byte expectedHigh, byte expectedLow) = ComputeChecksumAscii(frame.AsSpan(1, 5));
            if (frame[6] != expectedHigh || frame[7] != expectedLow)
            {
                throw new FormatException(
                    $"PLC 回傳封包 Checksum 驗證失敗：預期 {(char)expectedHigh}{(char)expectedLow}，" +
                    $"實際 {(char)frame[6]}{(char)frame[7]}（原始封包：{FormatHex(frame)}）。");
            }
        }

        // 第 1 碼：4~7（Bit0=4, Bit1=5, Bit2=6, Bit3=7）
        // 第 2 碼：0~3（Bit0=0, Bit1=1, Bit2=2, Bit3=3）
        // 第 3 碼：14~17（Bit0=14, Bit1=15, Bit2=16, Bit3=17）
        // 第 4 碼：10~13（Bit0=10, Bit1=11, Bit2=12, Bit3=13）
        int highNibbleByte0 = ParseAsciiHexNibble(frame[1]);
        int lowNibbleByte0 = ParseAsciiHexNibble(frame[2]);
        int highNibbleByte1 = ParseAsciiHexNibble(frame[3]);
        int lowNibbleByte1 = ParseAsciiHexNibble(frame[4]);

        bool[] states = new bool[16];
        for (int bit = 0; bit < 4; bit++)
        {
            states[bit] = (lowNibbleByte0 & (1 << bit)) != 0;          // 0~3
            states[4 + bit] = (highNibbleByte0 & (1 << bit)) != 0;     // 4~7
            states[8 + bit] = (lowNibbleByte1 & (1 << bit)) != 0;      // 10~13
            states[12 + bit] = (highNibbleByte1 & (1 << bit)) != 0;    // 14~17
        }

        return states;
    }

    /// <summary>
    /// 計算 FX3U 檢查碼（所有位元組總和取低 8 位元，回傳 2 個大寫 ASCII 十六進位位元組）。
    /// </summary>
    public static (byte HighAscii, byte LowAscii) ComputeChecksumAscii(ReadOnlySpan<byte> dataIncludingEtx)
    {
        int sum = 0;
        for (int i = 0; i < dataIncludingEtx.Length; i++)
        {
            sum += dataIncludingEtx[i];
        }

        string hex = (sum & 0xFF).ToString("X2");
        return ((byte)hex[0], (byte)hex[1]);
    }

    /// <summary>
    /// 將位元組陣列格式化為空白分隔的大寫 HEX 字串。
    /// </summary>
    public static string FormatHex(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(bytes.Length * 3 - 1);
        for (int i = 0; i < bytes.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(' ');
            }

            sb.Append(bytes[i].ToString("X2"));
        }

        return sb.ToString();
    }

    private static int ParseAsciiHexNibble(byte asciiByte)
    {
        char c = (char)asciiByte;
        return c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'A' and <= 'F' => c - 'A' + 10,
            >= 'a' and <= 'f' => c - 'a' + 10,
            _ => throw new FormatException($"無效的 ASCII 十六進位字元：0x{asciiByte:X2}")
        };
    }

    private async Task<byte[]> SendReadCommandAsync(byte[] command, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SerialPort port = EnsureConnectedPort();
            port.ReadTimeout = TimeoutMs;
            port.WriteTimeout = TimeoutMs;
            port.DiscardInBuffer();

            Log("TX", FormatHex(command));
            await port.BaseStream.WriteAsync(command, cancellationToken).ConfigureAwait(false);
            await port.BaseStream.FlushAsync(cancellationToken).ConfigureAwait(false);

            byte[] response = await ReadIoFrameAsync(port, TimeoutMs, cancellationToken).ConfigureAwait(false);
            Log("RX", FormatHex(response));
            return response;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private async Task SendForceCommandAsync(byte[] command, string pointName, bool turnOn, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SerialPort port = EnsureConnectedPort();
            port.ReadTimeout = TimeoutMs;
            port.WriteTimeout = TimeoutMs;
            port.DiscardInBuffer();

            Log("TX", $"{FormatHex(command)} ({pointName} {(turnOn ? "ON" : "OFF")})");
            await port.BaseStream.WriteAsync(command, cancellationToken).ConfigureAwait(false);
            await port.BaseStream.FlushAsync(cancellationToken).ConfigureAwait(false);

            byte ack = await ReadSingleByteAsync(port, TimeoutMs, cancellationToken).ConfigureAwait(false);
            Log("RX", ack.ToString("X2"));

            if (ack == Ack)
            {
                return;
            }

            if (ack == Nak)
            {
                throw new InvalidOperationException($"PLC 拒絕強制輸出指令（收到 NAK 0x15）：{pointName} {(turnOn ? "ON" : "OFF")}。");
            }

            throw new FormatException($"PLC 強制輸出回應異常：預期 ACK (0x06)，實際收到 0x{ack:X2}。");
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private SerialPort EnsureConnectedPort()
    {
        if (_serialPort is null || !_serialPort.IsOpen)
        {
            throw new InvalidOperationException("尚未連接至三菱 PLC FX3U，請先開啟 COM Port 連線。");
        }

        return _serialPort;
    }

    private static async Task<byte[]> ReadIoFrameAsync(SerialPort port, int timeoutMs, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeoutMs);

        byte[] buffer = new byte[8];
        byte[] single = new byte[1];

        try
        {
            // 等待 STX (0x02)
            while (true)
            {
                int read = await port.BaseStream.ReadAsync(single, timeoutCts.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    continue;
                }

                if (single[0] == Nak)
                {
                    throw new InvalidOperationException("PLC 回傳 NAK (0x15)，讀取指令失敗。");
                }

                if (single[0] == Stx)
                {
                    buffer[0] = Stx;
                    break;
                }
            }

            // 讀取剩餘 7 Bytes（4 ASCII 資料 + ETX + 2 Checksum）
            int offset = 1;
            while (offset < buffer.Length)
            {
                int read = await port.BaseStream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), timeoutCts.Token).ConfigureAwait(false);
                offset += read;
            }

            return buffer;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"等待 PLC 回傳資料逾時（超過 {timeoutMs} ms）。");
        }
    }

    private static async Task<byte> ReadSingleByteAsync(SerialPort port, int timeoutMs, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeoutMs);

        byte[] single = new byte[1];
        try
        {
            while (true)
            {
                int read = await port.BaseStream.ReadAsync(single, timeoutCts.Token).ConfigureAwait(false);
                if (read > 0)
                {
                    return single[0];
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"等待 PLC 回應 ACK 逾時（超過 {timeoutMs} ms）。");
        }
    }

    private void Log(string direction, string message)
    {
        CommunicationLogged?.Invoke(direction, message);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Disconnect();
        _ioLock.Dispose();
    }
}
