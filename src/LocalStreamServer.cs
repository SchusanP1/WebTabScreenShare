using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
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
        private readonly object _listenerLock = new object();
        private readonly List<TcpClient> _activeClients = new List<TcpClient>();

        private TcpListener _listenerV4;
        private TcpListener _listenerV6;
        private Thread _acceptThreadV4;
        private Thread _acceptThreadV6;
        private Thread _captureThread;

        private volatile bool _running;
        private volatile bool _sharing;
        private volatile bool _allowLanAccess;
        private volatile int _targetFps = 15;
        private volatile int _autoRefreshSeconds = 3;
        private volatile bool _lastShieldActive;
        private int _streamClientCount;
        private long _lastViewerSeenTicks;

        private CaptureSourceItem _currentSource;
        private byte[] _latestJpeg;
        private int _latestWidth;
        private int _latestHeight;
        private long _frameSeq;

        public int Port { get; private set; }

        public string Url
        {
            get { return string.Format("http://localhost:{0}", Port); }
        }

        public bool AllowLanAccess
        {
            get { return _allowLanAccess; }
        }

        public string LanUrl
        {
            get
            {
                if (!_allowLanAccess) return null;
                string ip = GetBestLanIpv4();
                if (string.IsNullOrEmpty(ip)) return null;
                return string.Format("http://{0}:{1}", ip, Port);
            }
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

        public int AutoRefreshSeconds
        {
            get { return _autoRefreshSeconds; }
            set { _autoRefreshSeconds = Math.Max(0, Math.Min(60, value)); }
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

            BindListeners(false);

            _captureThread = new Thread(CaptureLoop);
            _captureThread.IsBackground = true;
            _captureThread.Name = "ScreenCaptureLoop";
            _captureThread.Start();

            StartAcceptThreads();
        }

        public void SetAllowLanAccess(bool enable)
        {
            if (_allowLanAccess == enable) return;
            lock (_listenerLock)
            {
                _allowLanAccess = enable;
                if (!_running) return;

                StopListenersOnly();
                BindListeners(enable);
                StartAcceptThreads();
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

            lock (_listenerLock)
            {
                StopListenersOnly();
            }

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

        private void StopListenersOnly()
        {
            try { if (_listenerV4 != null) _listenerV4.Stop(); } catch { }
            try { if (_listenerV6 != null) _listenerV6.Stop(); } catch { }
            _listenerV4 = null;
            _listenerV6 = null;
        }

        private void StartAcceptThreads()
        {
            if (_listenerV4 != null)
            {
                _acceptThreadV4 = new Thread(AcceptLoop);
                _acceptThreadV4.IsBackground = true;
                _acceptThreadV4.Name = "LocalHttpAcceptV4";
                _acceptThreadV4.Start(_listenerV4);
            }

            if (_listenerV6 != null)
            {
                _acceptThreadV6 = new Thread(AcceptLoop);
                _acceptThreadV6.IsBackground = true;
                _acceptThreadV6.Name = "LocalHttpAcceptV6";
                _acceptThreadV6.Start(_listenerV6);
            }
        }

        private void BindListeners(bool allowLan)
        {
            IPAddress bindV4 = allowLan ? IPAddress.Any : IPAddress.Loopback;

            // Keep the existing port if we are switching between Localhost and Phone/Hotspot mode
            int[] candidatePorts;
            if (Port > 0)
            {
                candidatePorts = new int[] { Port, 47832, 47833, 47834, 47835, 47836, 47837, 47838, 47839, 47840 };
            }
            else
            {
                candidatePorts = new int[20];
                for (int i = 0; i < 19; i++) candidatePorts[i] = 47832 + i;
                candidatePorts[19] = 0;
            }

            for (int i = 0; i < candidatePorts.Length; i++)
            {
                int p = candidatePorts[i];
                TcpListener v4 = null;
                TcpListener v6 = null;
                try
                {
                    v4 = new TcpListener(bindV4, p);
                    v4.Start(32);
                    int actualPort = ((IPEndPoint)v4.LocalEndpoint).Port;

                    try
                    {
                        // Also bind IPv6 loopback so http://localhost:<port> never hits IPv6 timeout on Windows
                        v6 = new TcpListener(IPAddress.IPv6Loopback, actualPort);
                        v6.Start(32);
                    }
                    catch
                    {
                        if (v6 != null) { try { v6.Stop(); } catch { } }
                        v6 = null;
                    }

                    _listenerV4 = v4;
                    _listenerV6 = v6;
                    Port = actualPort;
                    return;
                }
                catch
                {
                    if (v4 != null) { try { v4.Stop(); } catch { } }
                    if (v6 != null) { try { v6.Stop(); } catch { } }
                }
            }

            _listenerV4 = new TcpListener(bindV4, 0);
            _listenerV4.Start(32);
            Port = ((IPEndPoint)_listenerV4.LocalEndpoint).Port;
        }

        public static string GetBestLanIpv4()
        {
            string hotspotIp = null;
            string wifiIp = null;
            string anyPrivateIp = null;

            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    NetworkInterface nic = nics[i];
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                        continue;

                    string desc = (nic.Description ?? "") + " " + (nic.Name ?? "");
                    if (desc.IndexOf("VirtualBox", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        desc.IndexOf("VMware", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        desc.IndexOf("vEthernet", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        desc.IndexOf("WSL", StringComparison.OrdinalIgnoreCase) >= 0)
                        continue;

                    IPInterfaceProperties props = nic.GetIPProperties();
                    for (int j = 0; j < props.UnicastAddresses.Count; j++)
                    {
                        UnicastIPAddressInformation uni = props.UnicastAddresses[j];
                        if (uni.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        if (IPAddress.IsLoopback(uni.Address)) continue;

                        string ip = uni.Address.ToString();
                        if (ip.StartsWith("169.254.", StringComparison.Ordinal)) continue;

                        // Windows Mobile Hotspot default IP is 192.168.137.1
                        if (ip.StartsWith("192.168.137.", StringComparison.Ordinal))
                        {
                            hotspotIp = ip;
                        }
                        else if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                        {
                            if (wifiIp == null) wifiIp = ip;
                        }
                        else if (anyPrivateIp == null)
                        {
                            anyPrivateIp = ip;
                        }
                    }
                }
            }
            catch { }

            if (!string.IsNullOrEmpty(hotspotIp)) return hotspotIp;
            if (!string.IsNullOrEmpty(wifiIp)) return wifiIp;
            return anyPrivateIp;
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
                long lastSeen = Interlocked.Read(ref _lastViewerSeenTicks);
                bool recentlyHadViewer = viewers > 0 || (lastSeen > 0 && ((Stopwatch.GetTimestamp() - lastSeen) / (double)Stopwatch.Frequency) < 6.0);
                int effectiveFps = recentlyHadViewer ? _targetFps : 2;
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
                    // Listener was stopped (either app quit or LAN mode toggled)
                    break;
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
                    Interlocked.Exchange(ref _lastViewerSeenTicks, Stopwatch.GetTimestamp());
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
            Interlocked.Exchange(ref _lastViewerSeenTicks, Stopwatch.GetTimestamp());
            try
            {
                long lastSentSeq = -1;
                byte[] drainBuf = new byte[256];

                while (_running && client.Connected)
                {
                    Interlocked.Exchange(ref _lastViewerSeenTicks, Stopwatch.GetTimestamp());
                    try
                    {
                        while (stream.DataAvailable)
                        {
                            int r = stream.Read(drainBuf, 0, drainBuf.Length);
                            if (r <= 0) return;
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
                header[0] = 0x82;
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
                "{{\"sharing\":{0},\"source\":\"{1}\",\"fps\":{2},\"width\":{3},\"height\":{4},\"shieldActive\":{5},\"viewers\":{6},\"lanEnabled\":{7},\"autoRefreshSec\":{8}}}",
                _sharing ? "true" : "false",
                sourceName,
                _targetFps,
                w,
                h,
                _lastShieldActive ? "true" : "false",
                ConnectedViewers,
                _allowLanAccess ? "true" : "false",
                _autoRefreshSeconds);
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

        private string BuildViewerHtml()
        {
            // Pure zero-text viewer with inline newest screenshot + optional localhost auto-refresh:
            // - Embeds the latest captured JPEG directly inline (<img id="snap">) so every location.reload()
            //   paints the exact latest IntelliJ/IDE screen on byte 1 with ZERO white/black flash!
            // - On localhost/127.0.0.1, auto-reloads on the EXACT SAME URL every N seconds (configurable in app,
            //   default 3s) so Gemini in Chrome always gets a fresh tab refresh without manually clicking Refresh.
            // - On Phone / Hotspot LAN IPs, auto-reload is skipped so the phone gets pure 15 FPS WebSocket streaming.
            byte[] snapshot;
            lock (_frameLock)
            {
                snapshot = _latestJpeg;
            }

            string inlineImgTag = "";
            if (snapshot != null && snapshot.Length > 0)
            {
                string b64 = Convert.ToBase64String(snapshot);
                inlineImgTag = "<img id=\"snap\" src=\"data:image/jpeg;base64," + b64 + "\" alt=\"\">";
            }

            int refreshSec = _autoRefreshSeconds;

            return "<!DOCTYPE html>\n" +
"<html lang=\"en\">\n" +
"<head>\n" +
"<meta charset=\"utf-8\">\n" +
"<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n" +
"<title>WebTab Screen Share</title>\n" +
"<link rel=\"icon\" href=\"data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 64 64'%3E%3Crect width='64' height='64' rx='16' fill='%232563eb'/%3E%3Crect x='14' y='16' width='36' height='24' rx='4' fill='none' stroke='white' stroke-width='4'/%3E%3Cline x1='24' y1='48' x2='40' y2='48' stroke='white' stroke-width='4' stroke-linecap='round'/%3E%3Ccircle cx='48' cy='18' r='6' fill='%2322c55e'/%3E%3C/svg%3E\">\n" +
"<style>\n" +
"  * { box-sizing: border-box; margin: 0; padding: 0; }\n" +
"  html, body { width: 100%; height: 100%; background: #0b0d12; overflow: hidden; }\n" +
"  #snap, #liveVideo, #screen {\n" +
"    position: fixed;\n" +
"    inset: 0;\n" +
"    width: 100vw;\n" +
"    height: 100vh;\n" +
"    object-fit: contain;\n" +
"    display: block;\n" +
"    background: #0b0d12;\n" +
"  }\n" +
"  #liveVideo { opacity: 0.001; pointer-events: none; z-index: 1; }\n" +
"  #snap { z-index: 2; }\n" +
"  #screen { z-index: 3; opacity: 0; cursor: default; }\n" +
"  #screen.live { opacity: 1; }\n" +
"</style>\n" +
"</head>\n" +
"<body>\n" +
"  <video id=\"liveVideo\" muted autoplay playsinline></video>\n" +
"  " + inlineImgTag + "\n" +
"  <canvas id=\"screen\"></canvas>\n" +
"<script>\n" +
"(function() {\n" +
"  var AUTO_REFRESH_SEC = " + refreshSec.ToString() + ";\n" +
"  var isLocal = (location.hostname === 'localhost' || location.hostname === '127.0.0.1');\n" +
"  var canvas = document.getElementById('screen');\n" +
"  var ctx = canvas.getContext('2d', { alpha: false });\n" +
"  var liveVideo = document.getElementById('liveVideo');\n" +
"  var ws = null;\n" +
"  var decoding = false;\n" +
"  var pendingBlob = null;\n" +
"  var reconnectTimer = null;\n" +
"  var videoStreamReady = false;\n" +
"  var reloading = false;\n" +
"\n" +
"  function ensureVideoStream() {\n" +
"    if (videoStreamReady) return;\n" +
"    try {\n" +
"      if (canvas.captureStream && canvas.width > 0 && canvas.height > 0) {\n" +
"        liveVideo.srcObject = canvas.captureStream(15);\n" +
"        var p = liveVideo.play();\n" +
"        if (p && p.catch) p.catch(function() {});\n" +
"        videoStreamReady = true;\n" +
"      }\n" +
"    } catch (e) {}\n" +
"  }\n" +
"\n" +
"  function toggleMiniPopup() {\n" +
"    try {\n" +
"      ensureVideoStream();\n" +
"      if (document.pictureInPictureElement) {\n" +
"        document.exitPictureInPicture().catch(function() {});\n" +
"      } else if (document.pictureInPictureEnabled && liveVideo.requestPictureInPicture) {\n" +
"        liveVideo.requestPictureInPicture().catch(function() {});\n" +
"      }\n" +
"    } catch (e) {}\n" +
"  }\n" +
"\n" +
"  canvas.addEventListener('dblclick', toggleMiniPopup);\n" +
"  document.addEventListener('keydown', function(e) {\n" +
"    if ((e.key === 'p' || e.key === 'P') && !e.ctrlKey && !e.altKey && !e.metaKey) {\n" +
"      toggleMiniPopup();\n" +
"    }\n" +
"  });\n" +
"\n" +
"  function drawBlob(blob) {\n" +
"    if (reloading) return;\n" +
"    if (decoding) { pendingBlob = blob; return; }\n" +
"    decoding = true;\n" +
"    createImageBitmap(blob).then(function(bmp) {\n" +
"      if (canvas.width !== bmp.width || canvas.height !== bmp.height) {\n" +
"        canvas.width = bmp.width;\n" +
"        canvas.height = bmp.height;\n" +
"      }\n" +
"      ctx.drawImage(bmp, 0, 0);\n" +
"      bmp.close();\n" +
"      if (!canvas.classList.contains('live')) canvas.classList.add('live');\n" +
"      ensureVideoStream();\n" +
"      decoding = false;\n" +
"      if (pendingBlob) {\n" +
"        var next = pendingBlob;\n" +
"        pendingBlob = null;\n" +
"        drawBlob(next);\n" +
"      }\n" +
"    }).catch(function() { decoding = false; });\n" +
"  }\n" +
"\n" +
"  function connectWs() {\n" +
"    if (reloading) return;\n" +
"    if (ws && (ws.readyState === WebSocket.OPEN || ws.readyState === WebSocket.CONNECTING)) return;\n" +
"    var proto = location.protocol === 'https:' ? 'wss://' : 'ws://';\n" +
"    ws = new WebSocket(proto + location.host + '/ws');\n" +
"    ws.binaryType = 'blob';\n" +
"    ws.onmessage = function(ev) {\n" +
"      if (ev.data instanceof Blob) drawBlob(ev.data);\n" +
"    };\n" +
"    ws.onclose = function() { if (!reloading) scheduleReconnect(); };\n" +
"    ws.onerror = function() { try { ws.close(); } catch (e) {} };\n" +
"  }\n" +
"\n" +
"  function scheduleReconnect() {\n" +
"    if (reconnectTimer || reloading) return;\n" +
"    reconnectTimer = setTimeout(function() {\n" +
"      reconnectTimer = null;\n" +
"      connectWs();\n" +
"    }, 800);\n" +
"  }\n" +
"\n" +
"  function scheduleAutoRefresh() {\n" +
"    if (!isLocal || AUTO_REFRESH_SEC <= 0) return;\n" +
"    setTimeout(function() {\n" +
"      if (document.pictureInPictureElement) {\n" +
"        // Do not tear down PiP if user explicitly popped it out\n" +
"        scheduleAutoRefresh();\n" +
"        return;\n" +
"      }\n" +
"      reloading = true;\n" +
"      try { if (ws) ws.close(); } catch (e) {}\n" +
"      location.reload();\n" +
"    }, AUTO_REFRESH_SEC * 1000);\n" +
"  }\n" +
"\n" +
"  window.addEventListener('load', function() {\n" +
"    setTimeout(function() {\n" +
"      connectWs();\n" +
"      scheduleAutoRefresh();\n" +
"      if (navigator.wakeLock && navigator.wakeLock.request) {\n" +
"        navigator.wakeLock.request('screen').catch(function() {});\n" +
"      }\n" +
"    }, 25);\n" +
"  });\n" +
"})();\n" +
"</script>\n" +
"</body>\n" +
"</html>";
        }
    }
}
