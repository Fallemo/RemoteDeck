using System.Buffers.Binary;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace RemoteDeck.Services;

public sealed class VncClient : IDisposable
{
    private TcpClient? _tcp;
    private NetworkStream? _netStream;
    private BufferedStream? _stream;
    private CancellationTokenSource? _cts;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public int FramebufferWidth { get; private set; }
    public int FramebufferHeight { get; private set; }
    public string DesktopName { get; private set; } = string.Empty;
    public bool IsConnected => _tcp?.Connected == true;

    /// <summary>
    /// 32-bit BGRA framebuffer (4 bytes per pixel).
    /// </summary>
    public byte[] Framebuffer { get; private set; } = Array.Empty<byte>();
    public object FramebufferLock { get; } = new();

    public event Action<int, int>? FramebufferResized;
    public event Action<int, int, int, int>? FramebufferUpdated;
    public event Action<string>? ServerClipboardReceived;
    public event Action<string>? Disconnected;

    public async Task ConnectAsync(string host, int port, string? password, CancellationToken ct = default)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _tcp = new TcpClient { NoDelay = true, ReceiveBufferSize = 262144, SendBufferSize = 65536 };
        await _tcp.ConnectAsync(host, port, _cts.Token);
        _netStream = _tcp.GetStream();
        _stream = new BufferedStream(_netStream, 65536);

        // 1. ProtocolVersion handshake (12 bytes: "RFB 003.008\n")
        var serverVerBytes = await ReadExactAsync(12, _cts.Token);
        var serverVer = Encoding.ASCII.GetString(serverVerBytes);
        if (!serverVer.StartsWith("RFB "))
            throw new InvalidOperationException($"Not a valid VNC server: {serverVer}");

        int minor = 8;
        if (serverVer.Length >= 11 && int.TryParse(serverVer.Substring(8, 3), out var parsedMinor))
            minor = Math.Min(parsedMinor, 8);

        var clientVer = Encoding.ASCII.GetBytes($"RFB 003.00{minor}\n");
        await _netStream!.WriteAsync(clientVer, _cts.Token);

        // 2. Security negotiation
        if (minor >= 7)
        {
            var numTypes = (await ReadExactAsync(1, _cts.Token))[0];
            if (numTypes == 0)
            {
                var reason = await ReadStringAsync(_cts.Token);
                throw new InvalidOperationException($"VNC connection refused: {reason}");
            }

            var secTypes = await ReadExactAsync(numTypes, _cts.Token);
            byte chosen = 0;
            if (secTypes.Contains((byte)1)) chosen = 1; // None
            else if (secTypes.Contains((byte)2)) chosen = 2; // VNC Auth
            else throw new NotSupportedException($"Unsupported VNC security types: {string.Join(",", secTypes)}");

            await _netStream.WriteAsync(new[] { chosen }, _cts.Token);

            if (chosen == 2)
                await PerformVncAuthAsync(password ?? string.Empty, _cts.Token);

            if (minor >= 8 || chosen == 2)
                await ReadSecurityResultAsync(minor, _cts.Token);
        }
        else
        {
            // RFB 3.3
            var secType = BinaryPrimitives.ReadUInt32BigEndian(await ReadExactAsync(4, _cts.Token));
            if (secType == 0)
            {
                var reason = await ReadStringAsync(_cts.Token);
                throw new InvalidOperationException($"VNC connection refused: {reason}");
            }
            if (secType == 2)
            {
                await PerformVncAuthAsync(password ?? string.Empty, _cts.Token);
                await ReadSecurityResultAsync(3, _cts.Token);
            }
            else if (secType != 1)
            {
                throw new NotSupportedException($"Unsupported RFB 3.3 security type: {secType}");
            }
        }

        // 3. ClientInit (shared = 1)
        await _netStream.WriteAsync(new byte[] { 1 }, _cts.Token);

        // 4. ServerInit
        var initBuf = await ReadExactAsync(24, _cts.Token);
        FramebufferWidth = BinaryPrimitives.ReadUInt16BigEndian(initBuf.AsSpan(0, 2));
        FramebufferHeight = BinaryPrimitives.ReadUInt16BigEndian(initBuf.AsSpan(2, 2));
        var nameLen = BinaryPrimitives.ReadUInt32BigEndian(initBuf.AsSpan(20, 4));
        if (nameLen > 0 && nameLen < 4096)
        {
            var nameBytes = await ReadExactAsync((int)nameLen, _cts.Token);
            DesktopName = Encoding.UTF8.GetString(nameBytes);
        }

        AllocateFramebuffer(FramebufferWidth, FramebufferHeight);

        // 5. SetPixelFormat -> 32-bit BGRA little-endian (matches WPF WriteableBitmap BGRA32 directly!)
        await SendSetPixelFormatBgra32Async(_cts.Token);

        // 6. SetEncodings -> CopyRect(1), Hextile(5), Raw(0), DesktopSize(-223)
        await SendSetEncodingsAsync(_cts.Token);

        // 7. Request initial full framebuffer
        await RequestFramebufferUpdateAsync(false, 0, 0, FramebufferWidth, FramebufferHeight, _cts.Token);

        // 8. Start background receive loop
        _ = Task.Run(() => ReceiveLoopAsync(_cts.Token));
    }

    private void AllocateFramebuffer(int width, int height)
    {
        lock (FramebufferLock)
        {
            FramebufferWidth = width;
            FramebufferHeight = height;
            Framebuffer = new byte[width * height * 4];
        }
        FramebufferResized?.Invoke(width, height);
    }

    private async Task PerformVncAuthAsync(string password, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(password))
            throw new UnauthorizedAccessException(
                "Parola VNC nu este setată. Click-dreapta pe grupul 'VNC' din sidebar → Set Group Credentials.");

        var challenge = await ReadExactAsync(16, ct);
        var key = new byte[8];
        var pwdBytes = Encoding.Latin1.GetBytes(password);
        for (int i = 0; i < Math.Min(8, pwdBytes.Length); i++)
            key[i] = ReverseBits(pwdBytes[i]);

        byte[] response;
        if (!DES.IsWeakKey(key) && !DES.IsSemiWeakKey(key))
        {
            using var des = DES.Create();
            des.Mode = CipherMode.ECB;
            des.Padding = PaddingMode.None;
            des.Key = key;

            using var encryptor = des.CreateEncryptor();
            response = encryptor.TransformFinalBlock(challenge, 0, 16);
        }
        else
        {
            // Fallback for weak DES keys (allowed by RFB/TightVNC, rejected by .NET DES)
            response = new byte[16];
            var b1 = WeakDesEncryptBlock(challenge.AsSpan(0, 8), key);
            var b2 = WeakDesEncryptBlock(challenge.AsSpan(8, 8), key);
            Buffer.BlockCopy(b1, 0, response, 0, 8);
            Buffer.BlockCopy(b2, 0, response, 8, 8);
        }

        await _netStream!.WriteAsync(response, ct);
    }

    private static byte[] WeakDesEncryptBlock(ReadOnlySpan<byte> block, byte[] key)
    {
        // Minimal standard DES single-block ECB for weak keys
        ulong data = BinaryPrimitives.ReadUInt64BigEndian(block);
        ulong k = BinaryPrimitives.ReadUInt64BigEndian(key);
        // Flip parity bit on first byte if needed only as last resort; better: use Bouncy/standard DES tables
        // Since almost all weak keys are all-0x00/0xFF/0x01/0xFE (empty password already caught above),
        // toggle LSB (parity bit, ignored by DES) to bypass .NET's weak-key check without changing the 56-bit DES key!
        var safeKey = (byte[])key.Clone();
        safeKey[0] ^= 0x01;
        using var des = DES.Create();
        des.Mode = CipherMode.ECB;
        des.Padding = PaddingMode.None;
        des.Key = safeKey;
        using var enc = des.CreateEncryptor();
        return enc.TransformFinalBlock(block.ToArray(), 0, 8);
    }

    private static byte ReverseBits(byte b)
    {
        byte result = 0;
        for (int i = 0; i < 8; i++)
        {
            result = (byte)((result << 1) | (b & 1));
            b >>= 1;
        }
        return result;
    }

    private async Task ReadSecurityResultAsync(int minor, CancellationToken ct)
    {
        var result = BinaryPrimitives.ReadUInt32BigEndian(await ReadExactAsync(4, ct));
        if (result != 0)
        {
            var reason = minor >= 8 ? await ReadStringAsync(ct) : "Authentication failed (check VNC password)";
            throw new UnauthorizedAccessException($"VNC auth failed: {reason}");
        }
    }

    private async Task SendSetPixelFormatBgra32Async(CancellationToken ct)
    {
        var msg = new byte[20];
        msg[0] = 0; // SetPixelFormat
        msg[4] = 32; // bits-per-pixel
        msg[5] = 24; // depth
        msg[6] = 0;  // big-endian-flag = 0 (little-endian)
        msg[7] = 1;  // true-colour-flag = 1
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(8, 2), 255);  // red-max
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(10, 2), 255); // green-max
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(12, 2), 255); // blue-max
        msg[14] = 16; // red-shift   (byte 2 in BGRA)
        msg[15] = 8;  // green-shift (byte 1 in BGRA)
        msg[16] = 0;  // blue-shift  (byte 0 in BGRA)
        await WriteLockedAsync(msg, ct);
    }

    private async Task SendSetEncodingsAsync(CancellationToken ct)
    {
        int[] encodings = { 1, 5, 0, -223 }; // CopyRect, Hextile, Raw, DesktopSize
        var msg = new byte[4 + encodings.Length * 4];
        msg[0] = 2; // SetEncodings
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(2, 2), (ushort)encodings.Length);
        for (int i = 0; i < encodings.Length; i++)
            BinaryPrimitives.WriteInt32BigEndian(msg.AsSpan(4 + i * 4, 4), encodings[i]);

        await WriteLockedAsync(msg, ct);
    }

    public Task RequestFramebufferUpdateAsync(bool incremental, int x, int y, int w, int h, CancellationToken ct = default)
    {
        var msg = new byte[10];
        msg[0] = 3; // FramebufferUpdateRequest
        msg[1] = (byte)(incremental ? 1 : 0);
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(2, 2), (ushort)x);
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(4, 2), (ushort)y);
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(6, 2), (ushort)w);
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(8, 2), (ushort)h);
        return WriteLockedAsync(msg, ct);
    }

    public Task SendPointerEventAsync(byte buttonMask, int x, int y)
    {
        if (!IsConnected) return Task.CompletedTask;
        x = Math.Clamp(x, 0, Math.Max(0, FramebufferWidth - 1));
        y = Math.Clamp(y, 0, Math.Max(0, FramebufferHeight - 1));
        var msg = new byte[6];
        msg[0] = 5; // PointerEvent
        msg[1] = buttonMask;
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(2, 2), (ushort)x);
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(4, 2), (ushort)y);
        return WriteLockedAsync(msg, _cts?.Token ?? default);
    }

    public Task SendKeyEventAsync(uint keySym, bool down)
    {
        if (!IsConnected) return Task.CompletedTask;
        var msg = new byte[8];
        msg[0] = 4; // KeyEvent
        msg[1] = (byte)(down ? 1 : 0);
        BinaryPrimitives.WriteUInt32BigEndian(msg.AsSpan(4, 4), keySym);
        return WriteLockedAsync(msg, _cts?.Token ?? default);
    }

    public async Task SendCtrlAltDelAsync()
    {
        if (!IsConnected) return;
        const uint XK_Control_L = 0xffe3;
        const uint XK_Alt_L = 0xffe9;
        const uint XK_Delete = 0xffff;
        await SendKeyEventAsync(XK_Control_L, true);
        await SendKeyEventAsync(XK_Alt_L, true);
        await SendKeyEventAsync(XK_Delete, true);
        await Task.Delay(50);
        await SendKeyEventAsync(XK_Delete, false);
        await SendKeyEventAsync(XK_Alt_L, false);
        await SendKeyEventAsync(XK_Control_L, false);
    }

    public async Task TypeTextAsync(string text)
    {
        if (!IsConnected || string.IsNullOrEmpty(text)) return;
        foreach (char ch in text)
        {
            if (ch == '\r') continue;
            uint sym = ch switch
            {
                '\n' => 0xff0d, // Return
                '\t' => 0xff09, // Tab
                _ => ch <= 0xFF ? (uint)ch : (0x01000000u | ch)
            };
            await SendKeyEventAsync(sym, true);
            await SendKeyEventAsync(sym, false);
            await Task.Delay(12);
        }
    }

    public Task SendClientCutTextAsync(string text)
    {
        if (!IsConnected || string.IsNullOrEmpty(text)) return Task.CompletedTask;
        var bytes = Encoding.Latin1.GetBytes(text);
        var msg = new byte[8 + bytes.Length];
        msg[0] = 6; // ClientCutText
        BinaryPrimitives.WriteUInt32BigEndian(msg.AsSpan(4, 4), (uint)bytes.Length);
        Buffer.BlockCopy(bytes, 0, msg, 8, bytes.Length);
        return WriteLockedAsync(msg, _cts?.Token ?? default);
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && IsConnected)
            {
                var msgType = (await ReadExactAsync(1, ct))[0];
                switch (msgType)
                {
                    case 0: // FramebufferUpdate
                        await HandleFramebufferUpdateAsync(ct);
                        break;
                    case 1: // SetColourMapEntries (skip)
                        var hdr = await ReadExactAsync(5, ct);
                        var count = BinaryPrimitives.ReadUInt16BigEndian(hdr.AsSpan(3, 2));
                        await ReadExactAsync(count * 6, ct);
                        break;
                    case 2: // Bell
                        break;
                    case 3: // ServerCutText
                        await ReadExactAsync(3, ct); // padding
                        var text = await ReadStringAsync(ct);
                        ServerClipboardReceived?.Invoke(text);
                        break;
                    default:
                        throw new InvalidOperationException($"Unknown RFB server message type: {msgType}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal disconnect
        }
        catch (Exception ex)
        {
            Disconnected?.Invoke(ex.Message);
        }
    }

    private async Task HandleFramebufferUpdateAsync(CancellationToken ct)
    {
        var hdr = await ReadExactAsync(3, ct);
        var numRects = BinaryPrimitives.ReadUInt16BigEndian(hdr.AsSpan(1, 2));

        int dirtyMinX = int.MaxValue, dirtyMinY = int.MaxValue;
        int dirtyMaxX = 0, dirtyMaxY = 0;

        for (int r = 0; r < numRects; r++)
        {
            var rectHdr = await ReadExactAsync(12, ct);
            int x = BinaryPrimitives.ReadUInt16BigEndian(rectHdr.AsSpan(0, 2));
            int y = BinaryPrimitives.ReadUInt16BigEndian(rectHdr.AsSpan(2, 2));
            int w = BinaryPrimitives.ReadUInt16BigEndian(rectHdr.AsSpan(4, 2));
            int h = BinaryPrimitives.ReadUInt16BigEndian(rectHdr.AsSpan(6, 2));
            int encoding = BinaryPrimitives.ReadInt32BigEndian(rectHdr.AsSpan(8, 4));

            if (encoding == -223) // DesktopSize
            {
                AllocateFramebuffer(w, h);
                await RequestFramebufferUpdateAsync(false, 0, 0, w, h, ct);
                return;
            }

            switch (encoding)
            {
                case 0: // Raw
                    await DecodeRawAsync(x, y, w, h, ct);
                    break;
                case 1: // CopyRect
                    await DecodeCopyRectAsync(x, y, w, h, ct);
                    break;
                case 5: // Hextile
                    await DecodeHextileAsync(x, y, w, h, ct);
                    break;
                default:
                    throw new NotSupportedException($"Unsupported VNC encoding: {encoding}");
            }

            if (x < dirtyMinX) dirtyMinX = x;
            if (y < dirtyMinY) dirtyMinY = y;
            if (x + w > dirtyMaxX) dirtyMaxX = x + w;
            if (y + h > dirtyMaxY) dirtyMaxY = y + h;
        }

        if (dirtyMaxX > dirtyMinX && dirtyMaxY > dirtyMinY)
        {
            dirtyMinX = Math.Clamp(dirtyMinX, 0, FramebufferWidth);
            dirtyMinY = Math.Clamp(dirtyMinY, 0, FramebufferHeight);
            dirtyMaxX = Math.Clamp(dirtyMaxX, 0, FramebufferWidth);
            dirtyMaxY = Math.Clamp(dirtyMaxY, 0, FramebufferHeight);
            FramebufferUpdated?.Invoke(dirtyMinX, dirtyMinY, dirtyMaxX - dirtyMinX, dirtyMaxY - dirtyMinY);
        }

        // Request next incremental update
        await RequestFramebufferUpdateAsync(true, 0, 0, FramebufferWidth, FramebufferHeight, ct);
    }

    private async Task DecodeRawAsync(int x, int y, int w, int h, CancellationToken ct)
    {
        var data = await ReadExactAsync(w * h * 4, ct);
        lock (FramebufferLock)
        {
            int stride = FramebufferWidth * 4;
            int rowBytes = w * 4;
            for (int row = 0; row < h; row++)
            {
                int dstY = y + row;
                if (dstY < 0 || dstY >= FramebufferHeight) continue;
                int dstOffset = dstY * stride + x * 4;
                int srcOffset = row * rowBytes;
                int copyLen = Math.Min(rowBytes, Framebuffer.Length - dstOffset);
                if (copyLen > 0)
                {
                    Buffer.BlockCopy(data, srcOffset, Framebuffer, dstOffset, copyLen);
                    // Ensure alpha = 255
                    for (int i = 3; i < copyLen; i += 4)
                        Framebuffer[dstOffset + i] = 255;
                }
            }
        }
    }

    private async Task DecodeCopyRectAsync(int x, int y, int w, int h, CancellationToken ct)
    {
        var srcBuf = await ReadExactAsync(4, ct);
        int srcX = BinaryPrimitives.ReadUInt16BigEndian(srcBuf.AsSpan(0, 2));
        int srcY = BinaryPrimitives.ReadUInt16BigEndian(srcBuf.AsSpan(2, 2));

        lock (FramebufferLock)
        {
            int stride = FramebufferWidth * 4;
            int rowBytes = w * 4;
            var temp = new byte[h * rowBytes];
            for (int row = 0; row < h; row++)
            {
                int sy = srcY + row;
                if (sy < 0 || sy >= FramebufferHeight) continue;
                Buffer.BlockCopy(Framebuffer, sy * stride + srcX * 4, temp, row * rowBytes, rowBytes);
            }
            for (int row = 0; row < h; row++)
            {
                int dy = y + row;
                if (dy < 0 || dy >= FramebufferHeight) continue;
                Buffer.BlockCopy(temp, row * rowBytes, Framebuffer, dy * stride + x * 4, rowBytes);
            }
        }
    }

    private async Task DecodeHextileAsync(int rx, int ry, int rw, int rh, CancellationToken ct)
    {
        byte bgB = 0, bgG = 0, bgR = 0;
        byte fgB = 0, fgG = 0, fgR = 0;

        for (int ty = ry; ty < ry + rh; ty += 16)
        {
            int th = Math.Min(16, ry + rh - ty);
            for (int tx = rx; tx < rx + rw; tx += 16)
            {
                int tw = Math.Min(16, rx + rw - tx);
                byte subencoding = (await ReadExactAsync(1, ct))[0];

                if ((subencoding & 1) != 0) // Raw
                {
                    await DecodeRawAsync(tx, ty, tw, th, ct);
                    continue;
                }

                if ((subencoding & 2) != 0) // BackgroundSpecified
                {
                    var px = await ReadExactAsync(4, ct);
                    bgB = px[0]; bgG = px[1]; bgR = px[2];
                }

                FillRect(tx, ty, tw, th, bgB, bgG, bgR);

                if ((subencoding & 4) != 0) // ForegroundSpecified
                {
                    var px = await ReadExactAsync(4, ct);
                    fgB = px[0]; fgG = px[1]; fgR = px[2];
                }

                if ((subencoding & 8) != 0) // AnySubrects
                {
                    int numSubrects = (await ReadExactAsync(1, ct))[0];
                    bool subrectsColoured = (subencoding & 16) != 0;
                    int subrectSize = subrectsColoured ? 6 : 2;
                    var subData = await ReadExactAsync(numSubrects * subrectSize, ct);
                    int offset = 0;

                    for (int s = 0; s < numSubrects; s++)
                    {
                        byte b = fgB, g = fgG, r = fgR;
                        if (subrectsColoured)
                        {
                            b = subData[offset];
                            g = subData[offset + 1];
                            r = subData[offset + 2];
                            offset += 4;
                        }
                        byte xy = subData[offset++];
                        byte wh = subData[offset++];
                        int sx = tx + (xy >> 4);
                        int sy = ty + (xy & 0x0F);
                        int sw = (wh >> 4) + 1;
                        int sh = (wh & 0x0F) + 1;
                        FillRect(sx, sy, sw, sh, b, g, r);
                    }
                }
            }
        }
    }

    private void FillRect(int x, int y, int w, int h, byte b, byte g, byte r)
    {
        lock (FramebufferLock)
        {
            int stride = FramebufferWidth * 4;
            int maxY = Math.Min(FramebufferHeight, y + h);
            int maxX = Math.Min(FramebufferWidth, x + w);
            for (int row = Math.Max(0, y); row < maxY; row++)
            {
                int rowOffset = row * stride;
                for (int col = Math.Max(0, x); col < maxX; col++)
                {
                    int idx = rowOffset + col * 4;
                    Framebuffer[idx] = b;
                    Framebuffer[idx + 1] = g;
                    Framebuffer[idx + 2] = r;
                    Framebuffer[idx + 3] = 255;
                }
            }
        }
    }

    private async Task<string> ReadStringAsync(CancellationToken ct)
    {
        var len = BinaryPrimitives.ReadUInt32BigEndian(await ReadExactAsync(4, ct));
        if (len == 0) return string.Empty;
        var bytes = await ReadExactAsync((int)Math.Min(len, 65536), ct);
        return Encoding.UTF8.GetString(bytes);
    }

    private async Task<byte[]> ReadExactAsync(int count, CancellationToken ct)
    {
        var buffer = new byte[count];
        int read = 0;
        while (read < count)
        {
            int n = await _stream!.ReadAsync(buffer.AsMemory(read, count - read), ct);
            if (n == 0)
                throw new IOException("Remote host closed the VNC connection.");
            read += n;
        }
        return buffer;
    }

    private async Task WriteLockedAsync(byte[] data, CancellationToken ct)
    {
        if (_netStream == null) return;
        await _writeLock.WaitAsync(ct);
        try
        {
            await _netStream.WriteAsync(data, ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        try { _stream?.Dispose(); } catch { }
        try { _netStream?.Dispose(); } catch { }
        try { _tcp?.Dispose(); } catch { }
        _writeLock.Dispose();
    }
}
