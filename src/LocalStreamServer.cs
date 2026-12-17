using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace WebTabScreenShare
{
    internal sealed class LocalStreamServer : IDisposable
    {
        private readonly ScreenCapturer _capturer;
        private readonly object _frameLock = new object();
        private readonly object _clientsLock = new object();
        private readonly List<TcpClient> _activeClients = new List<TcpClient>();

        private TcpListener _listenerV4;
        private TcpListener _listenerV6;
        private Thread _acceptThreadV4;
        private Thread _acceptThreadV6;
        private Thread _captureThread;

        private volatile bool _running;
        private volatile bool _sharing;
        private volatile int _targetFps = 15;
        private volatile bool _lastShieldActive;
        private int _streamClientCount;

        private CaptureSourceItem _currentSource;
        private byte[] _latestJpeg;
        private int _latestWidth;
        private int _latestHeight;
        private long _frameSeq;

        public int Port { get; private set; }
        public string Url
        {
            // localhost is treated as a Secure Context in Chrome (unlike raw 127.0.0.1 in some APIs)
            get { return string.Format("http://localhost:{0}", Port); }
        }

        public bool IsSharing
        {
            get { return _sharing; }
            set
            {
                _sharing = value;
                lock (_frameLock)
                {
                    Monitor.PulseAll(_frameLock);
                }
            }
        }

        public bool IsShieldActive
        {
            get { return _lastShieldActive; }
        }

        public int ConnectedViewers
        {
            get { return Thread.VolatileRead(ref _streamClientCount); }
        }

        public int TargetFps
        {
            get { return _targetFps; }
            set { _targetFps = Math.Max(4, Math.Min(30, value)); }
        }

        public AntiLoopMode AntiLoopMode
        {
            get { return _capturer.AntiLoopMode; }
            set { _capturer.AntiLoopMode = value; }
        }

        public long JpegQuality
        {
            get { return _capturer.JpegQuality; }
            set { _capturer.JpegQuality = value; }
        }

        public int MaxWidth
        {
            get { return _capturer.MaxWidth; }
            set { _capturer.MaxWidth = value; }
        }

        public CaptureSourceItem CurrentSource
        {
            get
            {
                lock (_frameLock)
                {
                    return _currentSource;
                }
            }
            set
            {
                lock (_frameLock)
                {
                    _currentSource = value;
                }
            }
        }

        public LocalStreamServer()
        {
            _capturer = new ScreenCapturer();
        }

        public void Start(CaptureSourceItem initialSource, bool startSharingImmediately)
        {
            if (_running) return;

            _currentSource = initialSource;
            _sharing = startSharingImmediately;
            _running = true;

            BindLocalhostListeners();

            _captureThread = new Thread(CaptureLoop);
            _captureThread.IsBackground = true;
            _captureThread.Name = "ScreenCaptureLoop";
            _captureThread.Start();

            _acceptThreadV4 = new Thread(AcceptLoop);
            _acceptThreadV4.IsBackground = true;
            _acceptThreadV4.Name = "LocalHttpAcceptV4";
            _acceptThreadV4.Start(_listenerV4);

            if (_listenerV6 != null)
            {
                _acceptThreadV6 = new Thread(AcceptLoop);
                _acceptThreadV6.IsBackground = true;
                _acceptThreadV6.Name = "LocalHttpAcceptV6";
                _acceptThreadV6.Start(_listenerV6);
            }
        }

        public void Stop()
        {
            if (!_running) return;
            _running = false;
            _sharing = false;

            lock (_frameLock)
            {
                Monitor.PulseAll(_frameLock);
            }

            try { if (_listenerV4 != null) _listenerV4.Stop(); } catch { }
            try { if (_listenerV6 != null) _listenerV6.Stop(); } catch { }

            lock (_clientsLock)
            {
                for (int i = 0; i < _activeClients.Count; i++)
                {
                    try { _activeClients[i].Close(); } catch { }
                }
                _activeClients.Clear();
            }
        }

        public void Dispose()
        {
            Stop();
        }

        private void BindLocalhostListeners()
        {
            // Bind both 127.0.0.1 and ::1 on the same port so http://localhost:<port> resolves instantly with zero IPv6 delay
            for (int p = 47832; p <= 47850; p++)
            {
                TcpListener v4 = null;
                TcpListener v6 = null;
                try
                {
                    v4 = new TcpListener(IPAddress.Loopback, p);
                    v4.Start(32);

                    try
                    {
                        v6 = new TcpListener(IPAddress.IPv6Loopback, p);
                        v6.Start(32);
                    }
                    catch
                    {
                        // IPv6 loopback may be disabled on some systems; IPv4 is still bound
                        if (v6 != null) { try { v6.Stop(); } catch { } }
                        v6 = null;
                    }

                    _listenerV4 = v4;
                    _listenerV6 = v6;
                    Port = p;
                    return;
                }
                catch
                {
                    if (v4 != null) { try { v4.Stop(); } catch { } }
                    if (v6 != null) { try { v6.Stop(); } catch { } }
                }
            }

            _listenerV4 = new TcpListener(IPAddress.Loopback, 0);
            _listenerV4.Start(32);
            Port = ((IPEndPoint)_listenerV4.LocalEndpoint).Port;

            try
            {
                _listenerV6 = new TcpListener(IPAddress.IPv6Loopback, Port);
                _listenerV6.Start(32);
            }
            catch
            {
                _listenerV6 = null;
            }
        }

        private void CaptureLoop()
        {
            Stopwatch sw = new Stopwatch();
            while (_running)
            {
                if (!_sharing)
                {
                    _lastShieldActive = false;
                    Thread.Sleep(100);
                    continue;
                }

                sw.Restart();
                CaptureSourceItem src = CurrentSource;
                if (src != null)
                {
                    try
                    {
                        CapturedFrame frame = _capturer.Capture(src);
                        if (frame != null && frame.JpegBytes != null && frame.JpegBytes.Length > 0)
                        {
                            _lastShieldActive = frame.ShieldTriggered;
                            lock (_frameLock)
                            {
                                _latestJpeg = frame.JpegBytes;
                                _latestWidth = frame.Width;
                                _latestHeight = frame.Height;
                                _frameSeq++;
                                Monitor.PulseAll(_frameLock);
                            }
                        }
                    }
                    catch
                    {
                        // Recover gracefully if monitor resolution or window changes mid-frame
                    }
                }

                int viewers = ConnectedViewers;
                int effectiveFps = viewers > 0 ? _targetFps : 2;
                int targetMs = Math.Max(30, 1000 / effectiveFps);
                int elapsed = (int)sw.ElapsedMilliseconds;
                int sleepMs = targetMs - elapsed;
                if (sleepMs > 0)
                {
                    int remaining = sleepMs;
                    while (remaining > 0 && _running)
                    {
                        int chunk = remaining > 40 ? 40 : remaining;
                        Thread.Sleep(chunk);
                        remaining -= chunk;
                        if (viewers == 0 && ConnectedViewers > 0)
                            break;
                    }
                }
            }
        }

        private void AcceptLoop(object state)
        {
            TcpListener listener = (TcpListener)state;
            while (_running)
            {
                try
                {
                    TcpClient client = listener.AcceptTcpClient();
                    client.NoDelay = true;
                    lock (_clientsLock)
                    {
                        _activeClients.Add(client);
                    }
                    ThreadPool.QueueUserWorkItem(HandleClient, client);
                }
                catch
                {
                    if (!_running) break;
                    Thread.Sleep(50);
                }
            }
        }

        private void HandleClient(object state)
        {
            TcpClient client = (TcpClient)state;
            try
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 8000;
                NetworkStream stream = client.GetStream();

                string rawRequest = ReadHttpRequestHeaders(stream);
                if (string.IsNullOrEmpty(rawRequest))
                    return;

                string[] lines = rawRequest.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                if (lines.Length == 0) return;

                string[] parts = lines[0].Split(' ');
                string path = parts.Length >= 2 ? parts[1] : "/";
                int qIdx = path.IndexOf('?');
                if (qIdx >= 0) path = path.Substring(0, qIdx);

                if (path == "/ws")
                {
                    string wsKey = ExtractHeader(lines, "Sec-WebSocket-Key");
                    if (!string.IsNullOrEmpty(wsKey))
                    {
                        HandleWebSocketStream(client, stream, wsKey);
                        return;
                    }
                    SendSimpleStatus(stream, "400 Bad Request", "text/plain", "Missing WebSocket key");
                }
                else if (path == "/" || path == "/index.html")
                {
                    SendHtmlResponse(stream, BuildViewerHtml());
                }
                else if (path == "/status")
                {
                    SendJsonResponse(stream, BuildStatusJson());
                }
                else if (path == "/frame.jpg")
                {
                    byte[] jpeg = GetLatestJpegSnapshot();
                    if (jpeg != null && _sharing)
                    {
                        SendBinaryResponse(stream, "image/jpeg", jpeg);
                    }
                    else
                    {
                        SendSimpleStatus(stream, "503 Service Unavailable", "text/plain", "Paused");
                    }
                }
                else if (path == "/stream")
                {
                    StreamMjpeg(stream);
                }
                else if (path == "/favicon.ico")
                {
                    SendSimpleStatus(stream, "204 No Content", "text/plain", "");
                }
                else
                {
                    SendSimpleStatus(stream, "404 Not Found", "text/plain", "Not Found");
                }
            }
            catch
            {
                // Client disconnected normally
            }
            finally
            {
                lock (_clientsLock)
                {
                    _activeClients.Remove(client);
                }
                try { client.Close(); } catch { }
            }
        }

        private static string ReadHttpRequestHeaders(NetworkStream stream)
        {
            byte[] buffer = new byte[8192];
            int total = 0;
            while (total < buffer.Length)
            {
                int n = stream.Read(buffer, total, buffer.Length - total);
                if (n <= 0) break;
                total += n;

                if (total >= 4)
                {
                    for (int i = Math.Max(0, total - n - 3); i <= total - 4; i++)
                    {
                        if (buffer[i] == '\r' && buffer[i + 1] == '\n' &&
                            buffer[i + 2] == '\r' && buffer[i + 3] == '\n')
                        {
                            return Encoding.ASCII.GetString(buffer, 0, total);
                        }
                    }
                }
            }

            if (total == 0) return null;
            return Encoding.ASCII.GetString(buffer, 0, total);
        }

        private static string ExtractHeader(string[] lines, string headerName)
        {
            string prefix = headerName + ":";
            for (int i = 1; i < lines.Length; i++)
            {
                if (lines[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return lines[i].Substring(prefix.Length).Trim();
                }
            }
            return null;
        }

        private void HandleWebSocketStream(TcpClient client, NetworkStream stream, string secWebSocketKey)
        {
            string acceptKey;
            using (SHA1 sha1 = SHA1.Create())
            {
                byte[] hash = sha1.ComputeHash(Encoding.ASCII.GetBytes(secWebSocketKey + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"));
                acceptKey = Convert.ToBase64String(hash);
            }

            string handshake =
                "HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                "Sec-WebSocket-Accept: " + acceptKey + "\r\n\r\n";

            byte[] hsBytes = Encoding.ASCII.GetBytes(handshake);
            stream.Write(hsBytes, 0, hsBytes.Length);
            stream.Flush();

            client.ReceiveTimeout = 0;
            client.SendTimeout = 5000;

            Interlocked.Increment(ref _streamClientCount);
            try
            {
                long lastSentSeq = -1;
                byte[] drainBuf = new byte[256];

                while (_running && client.Connected)
                {
                    // Drain any client pings/close frames cleanly without blocking
                    try
                    {
                        while (stream.DataAvailable)
                        {
                            int r = stream.Read(drainBuf, 0, drainBuf.Length);
                            if (r <= 0) return;
                            // Close frame opcode (0x08)
                            if ((drainBuf[0] & 0x0F) == 0x08) return;
                        }
                    }
                    catch
                    {
                        return;
                    }

                    byte[] frameBytes = null;
                    lock (_frameLock)
                    {
                        while (_running && (!_sharing || _latestJpeg == null || _frameSeq == lastSentSeq))
                        {
                            Monitor.Wait(_frameLock, 350);
                            if (!_running) break;
                            if (stream.DataAvailable) break;
                        }

                        if (!_running) break;
                        if (!_sharing || _latestJpeg == null || _frameSeq == lastSentSeq)
                            continue;

                        frameBytes = _latestJpeg;
                        lastSentSeq = _frameSeq;
                    }

                    if (frameBytes != null && frameBytes.Length > 0)
                    {
                        WriteWebSocketBinaryFrame(stream, frameBytes);
                    }
                }
            }
            catch
            {
                // Tab closed or WebSocket disconnected
            }
            finally
            {
                Interlocked.Decrement(ref _streamClientCount);
            }
        }

        private static void WriteWebSocketBinaryFrame(NetworkStream stream, byte[] payload)
        {
            int len = payload.Length;
            byte[] header;
            if (len <= 125)
            {
                header = new byte[2];
                header[0] = 0x82; // FIN + binary frame
                header[1] = (byte)len;
            }
            else if (len <= 65535)
            {
                header = new byte[4];
                header[0] = 0x82;
                header[1] = 126;
                header[2] = (byte)((len >> 8) & 0xFF);
                header[3] = (byte)(len & 0xFF);
            }
            else
            {
                header = new byte[10];
                header[0] = 0x82;
                header[1] = 127;
                ulong ulen = (ulong)len;
                for (int i = 0; i < 8; i++)
                {
                    header[9 - i] = (byte)(ulen & 0xFF);
                    ulen >>= 8;
                }
            }

            stream.Write(header, 0, header.Length);
            stream.Write(payload, 0, payload.Length);
            stream.Flush();
        }

        private byte[] GetLatestJpegSnapshot()
        {
            lock (_frameLock)
            {
                return _latestJpeg;
            }
        }

        private void StreamMjpeg(NetworkStream stream)
        {
            Interlocked.Increment(ref _streamClientCount);
            try
            {
                string header =
                    "HTTP/1.1 200 OK\r\n" +
                    "Cache-Control: no-cache, no-store, must-revalidate\r\n" +
                    "Pragma: no-cache\r\n" +
                    "Expires: 0\r\n" +
                    "Connection: close\r\n" +
                    "Content-Type: multipart/x-mixed-replace; boundary=frame\r\n\r\n";

                byte[] headerBytes = Encoding.ASCII.GetBytes(header);
                stream.Write(headerBytes, 0, headerBytes.Length);
                stream.Flush();

                long lastSentSeq = -1;

                while (_running)
                {
                    byte[] frameBytes = null;
                    lock (_frameLock)
                    {
                        while (_running && _sharing && (_latestJpeg == null || _frameSeq == lastSentSeq))
                        {
                            Monitor.Wait(_frameLock, 500);
                        }

                        if (!_running || !_sharing) break;

                        frameBytes = _latestJpeg;
                        lastSentSeq = _frameSeq;
                    }

                    if (frameBytes == null || frameBytes.Length == 0)
                        continue;

                    string partHeader = string.Format(
                        "--frame\r\nContent-Type: image/jpeg\r\nContent-Length: {0}\r\n\r\n",
                        frameBytes.Length);
                    byte[] partHeaderBytes = Encoding.ASCII.GetBytes(partHeader);
                    byte[] partFooterBytes = Encoding.ASCII.GetBytes("\r\n");

                    stream.Write(partHeaderBytes, 0, partHeaderBytes.Length);
                    stream.Write(frameBytes, 0, frameBytes.Length);
                    stream.Write(partFooterBytes, 0, partFooterBytes.Length);
                    stream.Flush();
                }
            }
            catch
            {
                // Tab closed or stream interrupted
            }
            finally
            {
                Interlocked.Decrement(ref _streamClientCount);
            }
        }

        private string BuildStatusJson()
        {
            CaptureSourceItem src = CurrentSource;
            string sourceName = src != null ? EscapeJson(src.ShortLabel) : "None";
            int w, h;
            lock (_frameLock)
            {
                w = _latestWidth;
                h = _latestHeight;
            }
            return string.Format(
                "{{\"sharing\":{0},\"source\":\"{1}\",\"fps\":{2},\"width\":{3},\"height\":{4},\"shieldActive\":{5},\"viewers\":{6}}}",
                _sharing ? "true" : "false",
                sourceName,
                _targetFps,
                w,
                h,
                _lastShieldActive ? "true" : "false",
                ConnectedViewers);
        }

        private static string EscapeJson(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", " ");
        }

        private static void SendHtmlResponse(NetworkStream stream, string html)
        {
            byte[] body = Encoding.UTF8.GetBytes(html);
            string headers = string.Format(
                "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nContent-Length: {0}\r\nConnection: close\r\n\r\n",
                body.Length);
            byte[] hb = Encoding.ASCII.GetBytes(headers);
            stream.Write(hb, 0, hb.Length);
            stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        private static void SendJsonResponse(NetworkStream stream, string json)
        {
            byte[] body = Encoding.UTF8.GetBytes(json);
            string headers = string.Format(
                "HTTP/1.1 200 OK\r\nContent-Type: application/json; charset=utf-8\r\nCache-Control: no-store\r\nContent-Length: {0}\r\nConnection: close\r\n\r\n",
                body.Length);
            byte[] hb = Encoding.ASCII.GetBytes(headers);
            stream.Write(hb, 0, hb.Length);
            stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        private static void SendBinaryResponse(NetworkStream stream, string contentType, byte[] data)
        {
            string headers = string.Format(
                "HTTP/1.1 200 OK\r\nContent-Type: {0}\r\nCache-Control: no-store\r\nContent-Length: {1}\r\nConnection: close\r\n\r\n",
                contentType, data.Length);
            byte[] hb = Encoding.ASCII.GetBytes(headers);
            stream.Write(hb, 0, hb.Length);
            stream.Write(data, 0, data.Length);
            stream.Flush();
        }

        private static void SendSimpleStatus(NetworkStream stream, string status, string contentType, string text)
        {
            byte[] body = Encoding.UTF8.GetBytes(text);
            string headers = string.Format(
                "HTTP/1.1 {0}\r\nContent-Type: {1}\r\nContent-Length: {2}\r\nConnection: close\r\n\r\n",
                status, contentType, body.Length);
            byte[] hb = Encoding.ASCII.GetBytes(headers);
            stream.Write(hb, 0, hb.Length);
            if (body.Length > 0)
                stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        private static string BuildViewerHtml()
        {
            // Minimal, instant-complete page using WebSocket -> <canvas> so:
            // 1. Chrome finishes page load immediately (readyState === "complete", zero tab spinner)
            // 2. Zero misleading DOM text ("Waiting for screen share...", etc.) in Chrome's PageContentAgent
            // 3. Full-resolution GPU-composited <canvas> pixels captured cleanly by Gemini in Chrome & Live
            return @"<!DOCTYPE html>
<html lang=""en"">
<head>
<meta charset=""utf-8"">
<meta name=""viewport"" content=""width=device-width, initial-scale=1"">
<title>WebTab Screen Share</title>
<link rel=""icon"" href=""data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 64 64'%3E%3Crect width='64' height='64' rx='16' fill='%232563eb'/%3E%3Crect x='14' y='16' width='36' height='24' rx='4' fill='none' stroke='white' stroke-width='4'/%3E%3Cline x1='24' y1='48' x2='40' y2='48' stroke='white' stroke-width='4' stroke-linecap='round'/%3E%3Ccircle cx='48' cy='18' r='6' fill='%2322c55e'/%3E%3C/svg%3E"">
<style>
  * { box-sizing: border-box; margin: 0; padding: 0; }
  html, body {
    width: 100%;
    height: 100%;
    background: #0b0d12;
    overflow: hidden;
  }
  main {
    width: 100vw;
    height: 100vh;
    display: flex;
    align-items: center;
    justify-content: center;
  }
  canvas {
    width: 100%;
    height: 100%;
    object-fit: contain;
    display: block;
    background: #0b0d12;
  }
  #keepalive {
    position: fixed;
    width: 1px;
    height: 1px;
    opacity: 0.001;
    pointer-events: none;
  }
</style>
</head>
<body>
  <main>
    <canvas id=""screen""></canvas>
    <video id=""keepalive"" muted autoplay playsinline></video>
  </main>
<script>
(function() {
  var canvas = document.getElementById('screen');
  // willReadFrequently keeps Skia 2D commits synchronous and avoids occluded GPU swap stalls
  var ctx = canvas.getContext('2d', { alpha: false, willReadFrequently: true });
  var keepalive = document.getElementById('keepalive');
  var ws = null;
  var decoding = false;
  var pendingBlob = null;
  var reconnectTimer = null;
  var keepaliveStarted = false;
  var frameCount = 0;

  function ensureKeepalive() {
    if (keepaliveStarted) return;
    try {
      if (canvas.captureStream && canvas.width > 0 && canvas.height > 0) {
        keepalive.srcObject = canvas.captureStream(15);
        var p = keepalive.play();
        if (p && p.catch) p.catch(function() {});
        keepaliveStarted = true;
      }
    } catch (e) {}
  }

  function drawBlob(blob) {
    if (decoding) {
      pendingBlob = blob;
      return;
    }
    decoding = true;
    createImageBitmap(blob).then(function(bmp) {
      if (canvas.width !== bmp.width || canvas.height !== bmp.height) {
        canvas.width = bmp.width;
        canvas.height = bmp.height;
      }
      ctx.drawImage(bmp, 0, 0);
      bmp.close();
      frameCount++;
      ensureKeepalive();
      decoding = false;
      if (pendingBlob) {
        var next = pendingBlob;
        pendingBlob = null;
        drawBlob(next);
      }
    }).catch(function() {
      decoding = false;
    });
  }

  function loadInitialFrame() {
    fetch('/frame.jpg?t=' + Date.now(), { cache: 'no-store' })
      .then(function(r) { return r.ok ? r.blob() : null; })
      .then(function(blob) { if (blob) drawBlob(blob); })
      .catch(function() {});
  }

  function connectWs() {
    if (ws && (ws.readyState === WebSocket.OPEN || ws.readyState === WebSocket.CONNECTING)) {
      return;
    }
    var proto = location.protocol === 'https:' ? 'wss://' : 'ws://';
    ws = new WebSocket(proto + location.host + '/ws');
    ws.binaryType = 'blob';

    ws.onmessage = function(ev) {
      if (ev.data instanceof Blob) {
        drawBlob(ev.data);
      }
    };

    ws.onclose = function() {
      scheduleReconnect();
    };

    ws.onerror = function() {
      try { ws.close(); } catch (e) {}
    };
  }

  function scheduleReconnect() {
    if (reconnectTimer) return;
    reconnectTimer = setTimeout(function() {
      reconnectTimer = null;
      connectWs();
    }, 900);
  }

  document.addEventListener('visibilitychange', function() {
    if (!document.hidden) {
      loadInitialFrame();
      connectWs();
    }
  });

  window.addEventListener('load', function() {
    setTimeout(function() {
      loadInitialFrame();
      connectWs();
      if (navigator.wakeLock && navigator.wakeLock.request) {
        navigator.wakeLock.request('screen').catch(function() {});
      }
    }, 40);
  });
})();
</script>
</body>
</html>";
        }
    }
}
