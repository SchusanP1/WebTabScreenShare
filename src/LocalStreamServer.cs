using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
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

        private TcpListener _listener;
        private Thread _acceptThread;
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
            get { return string.Format("http://127.0.0.1:{0}", Port); }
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

            _listener = BindLocalhostListener();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;

            _captureThread = new Thread(CaptureLoop);
            _captureThread.IsBackground = true;
            _captureThread.Name = "ScreenCaptureLoop";
            _captureThread.Start();

            _acceptThread = new Thread(AcceptLoop);
            _acceptThread.IsBackground = true;
            _acceptThread.Name = "LocalHttpAcceptLoop";
            _acceptThread.Start();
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

            try
            {
                if (_listener != null)
                    _listener.Stop();
            }
            catch { }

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

        private static TcpListener BindLocalhostListener()
        {
            // Try stable friendly ports first, then let OS choose a free localhost port
            for (int p = 47832; p <= 47850; p++)
            {
                TcpListener tl = null;
                try
                {
                    tl = new TcpListener(IPAddress.Loopback, p);
                    tl.Start(32);
                    return tl;
                }
                catch
                {
                    if (tl != null)
                    {
                        try { tl.Stop(); } catch { }
                    }
                }
            }

            TcpListener fallback = new TcpListener(IPAddress.Loopback, 0);
            fallback.Start(32);
            return fallback;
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
                    // Sleep in small slices so Stop() or new viewer connection wakes quickly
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

        private void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    TcpClient client = _listener.AcceptTcpClient();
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

                string requestLine = ReadRequestLine(stream);
                if (string.IsNullOrEmpty(requestLine))
                    return;

                string[] parts = requestLine.Split(' ');
                string path = parts.Length >= 2 ? parts[1] : "/";
                int qIdx = path.IndexOf('?');
                if (qIdx >= 0) path = path.Substring(0, qIdx);

                if (path == "/" || path == "/index.html")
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

        private static string ReadRequestLine(NetworkStream stream)
        {
            byte[] buffer = new byte[4096];
            int total = 0;
            while (total < buffer.Length)
            {
                int n = stream.Read(buffer, total, buffer.Length - total);
                if (n <= 0) break;
                total += n;

                // Stop as soon as we see end of HTTP headers (\r\n\r\n)
                if (total >= 4)
                {
                    for (int i = Math.Max(0, total - n - 3); i <= total - 4; i++)
                    {
                        if (buffer[i] == '\r' && buffer[i + 1] == '\n' &&
                            buffer[i + 2] == '\r' && buffer[i + 3] == '\n')
                        {
                            string all = Encoding.ASCII.GetString(buffer, 0, total);
                            int lineEnd = all.IndexOf("\r\n", StringComparison.Ordinal);
                            return lineEnd > 0 ? all.Substring(0, lineEnd) : all;
                        }
                    }
                }
            }

            if (total == 0) return null;
            string fallback = Encoding.ASCII.GetString(buffer, 0, total);
            int idx = fallback.IndexOf("\r\n", StringComparison.Ordinal);
            return idx > 0 ? fallback.Substring(0, idx) : fallback;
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

                        if (!_running) break;

                        if (!_sharing)
                        {
                            // Wait cleanly if paused; let viewer status poller show paused UI
                            break;
                        }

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
    color: #e2e8f0;
    font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif;
    overflow: hidden;
    user-select: none;
  }
  #stage {
    width: 100vw;
    height: 100vh;
    display: flex;
    align-items: center;
    justify-content: center;
    position: relative;
  }
  #stream {
    width: 100%;
    height: 100%;
    object-fit: contain;
    display: block;
    background: #0b0d12;
  }
  #stream.hidden {
    display: none;
  }
  #overlay {
    position: absolute;
    inset: 0;
    display: none;
    align-items: center;
    justify-content: center;
    background: #0b0d12;
    text-align: center;
    padding: 24px;
  }
  #overlay.visible {
    display: flex;
  }
  .card {
    background: #141821;
    border: 1px solid #262d3d;
    border-radius: 16px;
    padding: 28px 34px;
    max-width: 420px;
    box-shadow: 0 20px 50px rgba(0,0,0,0.45);
  }
  .card h1 {
    font-size: 18px;
    font-weight: 600;
    margin-bottom: 8px;
    color: #f8fafc;
  }
  .card p {
    font-size: 13.5px;
    color: #94a3b8;
    line-height: 1.5;
  }
  #hud {
    position: fixed;
    top: 14px;
    right: 14px;
    display: flex;
    align-items: center;
    gap: 8px;
    background: rgba(17, 20, 28, 0.82);
    backdrop-filter: blur(10px);
    border: 1px solid rgba(255, 255, 255, 0.1);
    border-radius: 999px;
    padding: 6px 12px;
    font-size: 12px;
    color: #cbd5e1;
    opacity: 0;
    transition: opacity 0.35s ease;
    pointer-events: none;
    z-index: 10;
  }
  #hud.show {
    opacity: 1;
  }
  .dot {
    width: 8px;
    height: 8px;
    border-radius: 50%;
    background: #22c55e;
    box-shadow: 0 0 8px rgba(34, 197, 94, 0.8);
  }
  .dot.paused {
    background: #f59e0b;
    box-shadow: none;
  }
  .dot.offline {
    background: #ef4444;
    box-shadow: none;
  }
</style>
</head>
<body>
  <div id=""stage"">
    <img id=""stream"" src=""/stream"" alt=""Live local screen share"">
    <div id=""overlay"">
      <div class=""card"">
        <h1 id=""ov-title"">Waiting for screen share...</h1>
        <p id=""ov-sub"">Keep WebTab Screen Share running locally. This tab reconnects automatically.</p>
      </div>
    </div>
  </div>
  <div id=""hud"">
    <span id=""hud-dot"" class=""dot""></span>
    <span id=""hud-text"">LIVE · Local</span>
  </div>
<script>
(function() {
  var img = document.getElementById('stream');
  var overlay = document.getElementById('overlay');
  var ovTitle = document.getElementById('ov-title');
  var ovSub = document.getElementById('ov-sub');
  var hud = document.getElementById('hud');
  var hudDot = document.getElementById('hud-dot');
  var hudText = document.getElementById('hud-text');

  var hideTimer = null;
  var streamActive = true;
  var reconnectTimer = null;

  function showHudBriefly() {
    hud.classList.add('show');
    if (hideTimer) clearTimeout(hideTimer);
    hideTimer = setTimeout(function() {
      hud.classList.remove('show');
    }, 1800);
  }

  document.addEventListener('mousemove', showHudBriefly);

  function showOverlay(title, sub, dotClass) {
    ovTitle.textContent = title;
    ovSub.textContent = sub;
    overlay.classList.add('visible');
    img.classList.add('hidden');
    hudDot.className = 'dot ' + dotClass;
  }

  function hideOverlay() {
    overlay.classList.remove('visible');
    img.classList.remove('hidden');
    hudDot.className = 'dot';
  }

  function reconnectStream() {
    if (reconnectTimer) return;
    reconnectTimer = setTimeout(function() {
      reconnectTimer = null;
      img.src = '/stream?t=' + Date.now();
    }, 600);
  }

  img.addEventListener('load', function() {
    streamActive = true;
    hideOverlay();
  });

  img.addEventListener('error', function() {
    streamActive = false;
    reconnectStream();
  });

  async function pollStatus() {
    try {
      var res = await fetch('/status', { cache: 'no-store' });
      if (!res.ok) throw new Error('offline');
      var data = await res.json();
      if (!data.sharing) {
        showOverlay('Screen Sharing Paused', 'Click Resume in WebTab Screen Share to continue streaming.', 'paused');
        hudText.textContent = 'Paused';
        streamActive = false;
      } else {
        var shieldNote = data.shieldActive ? ' · Anti-Loop Shield' : '';
        hudText.textContent = 'LIVE · ' + data.source + shieldNote;
        if (!streamActive) {
          streamActive = true;
          img.src = '/stream?t=' + Date.now();
          hideOverlay();
        }
      }
    } catch (e) {
      streamActive = false;
      showOverlay('WebTab Screen Share Closed', 'Start WebTab Screen Share again to resume viewing your screen here.', 'offline');
      hudText.textContent = 'Disconnected';
    }
  }

  setInterval(pollStatus, 1500);
  pollStatus();
})();
</script>
</body>
</html>";
        }
    }
}
