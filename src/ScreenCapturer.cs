using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace WebTabScreenShare
{
    internal enum CaptureSourceKind
    {
        SingleMonitor,
        AllMonitors,
        AppWindow
    }

    internal enum AntiLoopMode
    {
        SmartAuto,
        HoldLastFrame,
        SmartMask,
        Off
    }

    internal sealed class CaptureSourceItem
    {
        public CaptureSourceKind Kind { get; set; }
        public int MonitorIndex { get; set; }
        public IntPtr WindowHandle { get; set; }
        public string DisplayName { get; set; }
        public string ShortLabel { get; set; }

        public override string ToString()
        {
            return DisplayName;
        }
    }

    internal sealed class CapturedFrame
    {
        public byte[] JpegBytes { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public bool ShieldTriggered { get; set; }
    }

    internal sealed class ScreenCapturer
    {
        // Unique title signature matched in browser tab window titles to stop OBS-style recursion
        public const string ViewerTitleSignature = "WebTab Screen Share";

        private readonly uint _currentPid;
        private readonly ImageCodecInfo _jpegCodec;
        private byte[] _lastCleanJpeg;
        private int _lastCleanWidth;
        private int _lastCleanHeight;

        public AntiLoopMode AntiLoopMode { get; set; }
        public long JpegQuality { get; set; }
        public int MaxWidth { get; set; }
        public bool ShowCursor { get; set; }

        public ScreenCapturer()
        {
            _currentPid = (uint)Process.GetCurrentProcess().Id;
            _jpegCodec = FindJpegCodec();
            AntiLoopMode = AntiLoopMode.SmartAuto;
            JpegQuality = 84L;
            MaxWidth = 1920;
            ShowCursor = true;
        }

        public static List<CaptureSourceItem> EnumerateSources()
        {
            List<CaptureSourceItem> list = new List<CaptureSourceItem>();
            Screen[] screens = Screen.AllScreens;

            // Order displays intuitively: Primary display first as Display 1, then Secondary displays
            List<int> orderedIndices = new List<int>();
            for (int i = 0; i < screens.Length; i++)
            {
                if (screens[i].Primary) orderedIndices.Add(i);
            }
            for (int i = 0; i < screens.Length; i++)
            {
                if (!screens[i].Primary) orderedIndices.Add(i);
            }

            for (int n = 0; n < orderedIndices.Count; n++)
            {
                int idx = orderedIndices[n];
                Screen sc = screens[idx];
                string posTag = "";
                if (screens.Length > 1)
                {
                    if (sc.Bounds.Left < 0) posTag = " · Left";
                    else if (sc.Bounds.Left > 0) posTag = " · Right";
                }
                string primaryTag = sc.Primary ? " (Primary" + posTag + ")" : " (Secondary" + posTag + ")";
                string label = string.Format("Display {0} - {1}x{2}{3}",
                    n + 1, sc.Bounds.Width, sc.Bounds.Height, primaryTag);
                list.Add(new CaptureSourceItem
                {
                    Kind = CaptureSourceKind.SingleMonitor,
                    MonitorIndex = idx,
                    DisplayName = label,
                    ShortLabel = string.Format("Display {0}", n + 1)
                });
            }

            if (screens.Length > 1)
            {
                Rectangle virt = SystemInformation.VirtualScreen;
                list.Add(new CaptureSourceItem
                {
                    Kind = CaptureSourceKind.AllMonitors,
                    MonitorIndex = -1,
                    DisplayName = string.Format("All Displays Combined ({0}x{1})", virt.Width, virt.Height),
                    ShortLabel = "All Displays"
                });
            }

            // Also list open app windows so user can share ONLY IntelliJ / VS Code (zero personal tabs!)
            uint selfPid = (uint)Process.GetCurrentProcess().Id;
            IntPtr shellWnd = NativeMethods.GetShellWindow();
            List<CaptureSourceItem> windows = new List<CaptureSourceItem>();

            NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (hWnd == shellWnd) return true;
                if (!NativeMethods.IsWindowVisible(hWnd)) return true;
                if (NativeMethods.IsIconic(hWnd)) return true;
                if (NativeMethods.IsWindowCloaked(hWnd)) return true;

                uint pid;
                NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
                if (pid == selfPid) return true;

                int exStyle = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE);
                if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0) return true;

                string title = NativeMethods.GetWindowTitle(hWnd);
                if (string.IsNullOrWhiteSpace(title)) return true;

                // Never list our own viewer tab window as a capture source
                if (title.IndexOf(ViewerTitleSignature, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;

                // Skip Program Manager / system desktop overlays
                if (string.Equals(title, "Program Manager", StringComparison.OrdinalIgnoreCase))
                    return true;

                Rectangle bounds = NativeMethods.GetAccurateWindowBounds(hWnd);
                if (bounds.Width < 160 || bounds.Height < 120) return true;

                string procName = "";
                try
                {
                    using (Process p = Process.GetProcessById((int)pid))
                    {
                        procName = p.ProcessName;
                    }
                }
                catch { }

                string cleanTitle = title.Length > 42 ? title.Substring(0, 39) + "..." : title;
                string display = string.IsNullOrEmpty(procName)
                    ? string.Format("Window: {0}", cleanTitle)
                    : string.Format("Window: {0} ({1})", cleanTitle, procName);

                windows.Add(new CaptureSourceItem
                {
                    Kind = CaptureSourceKind.AppWindow,
                    WindowHandle = hWnd,
                    DisplayName = display,
                    ShortLabel = cleanTitle
                });
                return true;
            }, IntPtr.Zero);

            list.AddRange(windows);
            return list;
        }

        public CapturedFrame Capture(CaptureSourceItem source)
        {
            if (source == null) return null;

            if (source.Kind == CaptureSourceKind.AppWindow)
            {
                return CaptureSingleWindow(source.WindowHandle);
            }

            Rectangle captureBounds = GetMonitorBounds(source);
            if (captureBounds.Width <= 0 || captureBounds.Height <= 0)
                return null;

            bool shieldTriggered = false;
            List<Rectangle> viewerMaskRects = null;
            Region visibleViewerRegion = null;
            double visibleCoverage = 0.0;

            try
            {
                if (AntiLoopMode != AntiLoopMode.Off)
                {
                    visibleViewerRegion = ComputeVisibleViewerRegion(captureBounds, out viewerMaskRects, out visibleCoverage);
                }

                // HoldLastFrame always holds the last clean frame whenever viewer is visible.
                // SmartAuto only holds the last clean frame when Chrome fills almost the entire captured monitor (>= 88%)
                // so opening IntelliJ or any non-maximized app window over Chrome NEVER freezes the stream.
                bool shouldHoldLastClean =
                    visibleViewerRegion != null &&
                    _lastCleanJpeg != null &&
                    (AntiLoopMode == AntiLoopMode.HoldLastFrame ||
                     (AntiLoopMode == AntiLoopMode.SmartAuto && visibleCoverage >= 0.88));

                if (shouldHoldLastClean)
                {
                    return new CapturedFrame
                    {
                        JpegBytes = _lastCleanJpeg,
                        Width = _lastCleanWidth,
                        Height = _lastCleanHeight,
                        ShieldTriggered = true
                    };
                }

                using (Bitmap raw = new Bitmap(captureBounds.Width, captureBounds.Height, PixelFormat.Format32bppPArgb))
                {
                    using (Graphics g = Graphics.FromImage(raw))
                    {
                        g.CopyFromScreen(captureBounds.Left, captureBounds.Top, 0, 0, captureBounds.Size, CopyPixelOperation.SourceCopy);

                        if (ShowCursor)
                        {
                            DrawCursorOnGraphics(g, captureBounds.Left, captureBounds.Top);
                        }

                        if (visibleViewerRegion != null)
                        {
                            shieldTriggered = true;
                            bool drawHintCard = (AntiLoopMode == AntiLoopMode.SmartMask) ||
                                                (visibleCoverage >= 0.88 && _lastCleanJpeg == null);
                            PaintAntiLoopShield(g, visibleViewerRegion, viewerMaskRects, drawHintCard);
                        }
                    }

                    int outW, outH;
                    byte[] jpeg = EncodeJpeg(raw, MaxWidth, JpegQuality, out outW, out outH);

                    if (!shieldTriggered || visibleCoverage < 0.88)
                    {
                        _lastCleanJpeg = jpeg;
                        _lastCleanWidth = outW;
                        _lastCleanHeight = outH;
                    }

                    return new CapturedFrame
                    {
                        JpegBytes = jpeg,
                        Width = outW,
                        Height = outH,
                        ShieldTriggered = shieldTriggered
                    };
                }
            }
            finally
            {
                if (visibleViewerRegion != null)
                    visibleViewerRegion.Dispose();
            }
        }

        private CapturedFrame CaptureSingleWindow(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero || !NativeMethods.IsWindow(hWnd))
            {
                return RenderInfoFrame("Selected window was closed", "Pick another screen or window in WebTab Screen Share.");
            }

            if (NativeMethods.IsIconic(hWnd))
            {
                if (_lastCleanJpeg != null)
                {
                    return new CapturedFrame
                    {
                        JpegBytes = _lastCleanJpeg,
                        Width = _lastCleanWidth,
                        Height = _lastCleanHeight,
                        ShieldTriggered = false
                    };
                }
                return RenderInfoFrame("Selected window is minimized", "Restore the window to resume live capture.");
            }

            Rectangle r = NativeMethods.GetAccurateWindowBounds(hWnd);
            if (r.Width <= 0 || r.Height <= 0)
            {
                NativeMethods.RECT winRect;
                if (!NativeMethods.GetWindowRect(hWnd, out winRect))
                    return null;
                r = winRect.ToRectangle();
            }
            if (r.Width <= 0 || r.Height <= 0) return null;

            // Check if this window is mostly visible on screen (not covered by another full window).
            // GPU-accelerated apps like IntelliJ IDEA (Direct3D/OpenGL) return stale frames via PrintWindow while typing,
            // AND clicking a small floating Gemini Live pop-up over IntelliJ makes IntelliJ lose foreground focus!
            // Using CopyFromScreen whenever the window is foreground OR >= 50% uncovered keeps every typed character 100% live.
            bool useLiveDesktopCapture = false;
            IntPtr fgWnd = NativeMethods.GetForegroundWindow();
            if (fgWnd == hWnd)
            {
                useLiveDesktopCapture = true;
            }
            else if (fgWnd != IntPtr.Zero)
            {
                uint targetPid, fgPid;
                NativeMethods.GetWindowThreadProcessId(hWnd, out targetPid);
                NativeMethods.GetWindowThreadProcessId(fgWnd, out fgPid);
                if (targetPid != 0 && targetPid == fgPid)
                {
                    useLiveDesktopCapture = true;
                }
                else
                {
                    // If the foreground window (like Gemini's small floating Live pop-up) covers < 50% of IntelliJ,
                    // keep using live DWM CopyFromScreen so typing stays 100% up-to-date!
                    Rectangle fgRect = NativeMethods.GetAccurateWindowBounds(fgWnd);
                    Rectangle overlap = Rectangle.Intersect(r, fgRect);
                    double winArea = (double)r.Width * (double)r.Height;
                    double overlapArea = overlap.IsEmpty ? 0.0 : (double)overlap.Width * (double)overlap.Height;
                    if (winArea > 0 && (overlapArea / winArea) < 0.50)
                    {
                        useLiveDesktopCapture = true;
                    }
                }
            }

            using (Bitmap raw = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppPArgb))
            {
                bool ok = false;
                using (Graphics g = Graphics.FromImage(raw))
                {
                    g.Clear(Color.FromArgb(17, 19, 24));
                    if (useLiveDesktopCapture)
                    {
                        g.CopyFromScreen(r.Left, r.Top, 0, 0, r.Size, CopyPixelOperation.SourceCopy);
                        ok = true;
                    }
                    else
                    {
                        IntPtr hdc = g.GetHdc();
                        try
                        {
                            ok = NativeMethods.PrintWindow(hWnd, hdc, NativeMethods.PW_RENDERFULLCONTENT);
                            if (!ok)
                                ok = NativeMethods.PrintWindow(hWnd, hdc, 0);
                        }
                        finally
                        {
                            g.ReleaseHdc(hdc);
                        }
                    }

                    if (ok && ShowCursor)
                    {
                        DrawCursorOnGraphics(g, r.Left, r.Top);
                    }
                }

                if (!ok) return null;

                int outW, outH;
                byte[] jpeg = EncodeJpeg(raw, MaxWidth, JpegQuality, out outW, out outH);
                _lastCleanJpeg = jpeg;
                _lastCleanWidth = outW;
                _lastCleanHeight = outH;

                return new CapturedFrame
                {
                    JpegBytes = jpeg,
                    Width = outW,
                    Height = outH,
                    ShieldTriggered = false
                };
            }
        }

        private CapturedFrame RenderInfoFrame(string headline, string subtext)
        {
            using (Bitmap bmp = new Bitmap(1280, 720, PixelFormat.Format32bppPArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.FromArgb(15, 17, 23));
                using (Font f1 = new Font("Segoe UI", 24f, FontStyle.Bold))
                using (Font f2 = new Font("Segoe UI", 13f, FontStyle.Regular))
                using (SolidBrush b1 = new SolidBrush(Color.FromArgb(241, 245, 249)))
                using (SolidBrush b2 = new SolidBrush(Color.FromArgb(148, 163, 184)))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString(headline, f1, b1, new RectangleF(0, 290, 1280, 60), sf);
                    g.DrawString(subtext, f2, b2, new RectangleF(0, 355, 1280, 40), sf);
                }

                int outW, outH;
                byte[] jpeg = EncodeJpeg(bmp, 1280, 80L, out outW, out outH);
                return new CapturedFrame
                {
                    JpegBytes = jpeg,
                    Width = outW,
                    Height = outH,
                    ShieldTriggered = false
                };
            }
        }

        private Rectangle GetMonitorBounds(CaptureSourceItem source)
        {
            if (source.Kind == CaptureSourceKind.AllMonitors)
            {
                return SystemInformation.VirtualScreen;
            }

            Screen[] screens = Screen.AllScreens;
            if (screens.Length == 0) return Rectangle.Empty;

            int idx = source.MonitorIndex;
            if (idx < 0 || idx >= screens.Length)
                idx = 0;

            return screens[idx].Bounds;
        }

        /// <summary>
        /// Walks top-level windows in Z-order from topmost to bottommost.
        /// Any browser window displaying "WebTab Screen Share" on the captured monitor
        /// has its unoccluded (actually visible) region computed and returned for masking.
        /// Windows strictly above it (like IntelliJ or VS Code) are subtracted so split-screen
        /// or foreground IDEs stream 100% live without any false masking.
        /// </summary>
        private Region ComputeVisibleViewerRegion(Rectangle monitorBounds, out List<Rectangle> viewerRectsInFrame, out double coverageRatio)
        {
            List<Rectangle> foundRects = new List<Rectangle>();
            Region occludedAbove = new Region();
            occludedAbove.MakeEmpty();
            Region combinedVisibleViewer = new Region();
            combinedVisibleViewer.MakeEmpty();
            bool hasAnyVisibleViewer = false;
            coverageRatio = 0.0;

            IntPtr shellWnd = NativeMethods.GetShellWindow();

            NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (hWnd == shellWnd) return true;
                if (!NativeMethods.IsWindowVisible(hWnd)) return true;
                if (NativeMethods.IsIconic(hWnd)) return true;
                if (NativeMethods.IsWindowCloaked(hWnd)) return true;

                uint pid;
                NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
                // Ignore our own app window since it uses WDA_EXCLUDEFROMCAPTURE
                if (pid == _currentPid) return true;

                int exStyle = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE);
                if ((exStyle & NativeMethods.WS_EX_TRANSPARENT) != 0) return true;

                Rectangle winBounds = NativeMethods.GetAccurateWindowBounds(hWnd);
                if (winBounds.Width <= 0 || winBounds.Height <= 0) return true;

                Rectangle clipped = Rectangle.Intersect(winBounds, monitorBounds);
                if (clipped.IsEmpty) return true;

                string title = NativeMethods.GetWindowTitle(hWnd);
                bool isViewerWindow = !string.IsNullOrEmpty(title) &&
                    title.IndexOf(ViewerTitleSignature, StringComparison.OrdinalIgnoreCase) >= 0;

                if (isViewerWindow)
                {
                    using (Region viewerReg = new Region(clipped))
                    {
                        viewerReg.Exclude(occludedAbove);
                        // Convert to capture-bitmap coordinates
                        viewerReg.Translate(-monitorBounds.Left, -monitorBounds.Top);

                        using (Bitmap probe = new Bitmap(1, 1))
                        using (Graphics pg = Graphics.FromImage(probe))
                        {
                            if (!viewerReg.IsEmpty(pg))
                            {
                                combinedVisibleViewer.Union(viewerReg);
                                Rectangle frameRect = new Rectangle(
                                    clipped.Left - monitorBounds.Left,
                                    clipped.Top - monitorBounds.Top,
                                    clipped.Width,
                                    clipped.Height);
                                foundRects.Add(frameRect);
                                hasAnyVisibleViewer = true;
                            }
                        }
                    }
                    occludedAbove.Union(clipped);
                }
                else
                {
                    // Skip tiny toolwindows/overlays when computing occlusion so tooltips don't poke holes
                    if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) == 0 &&
                        (exStyle & NativeMethods.WS_EX_NOACTIVATE) == 0 &&
                        !string.IsNullOrWhiteSpace(title) &&
                        !string.Equals(title, "Program Manager", StringComparison.OrdinalIgnoreCase))
                    {
                        occludedAbove.Union(clipped);
                    }
                }

                return true;
            }, IntPtr.Zero);

            occludedAbove.Dispose();
            viewerRectsInFrame = foundRects;

            if (!hasAnyVisibleViewer)
            {
                combinedVisibleViewer.Dispose();
                return null;
            }

            // Compute exact unoccluded area coverage relative to monitor area
            double monitorArea = (double)monitorBounds.Width * (double)monitorBounds.Height;
            if (monitorArea > 0)
            {
                using (Matrix id = new Matrix())
                {
                    RectangleF[] scans = combinedVisibleViewer.GetRegionScans(id);
                    double visArea = 0.0;
                    for (int i = 0; i < scans.Length; i++)
                    {
                        visArea += (double)scans[i].Width * (double)scans[i].Height;
                    }
                    coverageRatio = visArea / monitorArea;
                }
            }

            return combinedVisibleViewer;
        }

        private void PaintAntiLoopShield(Graphics g, Region visibleViewerRegion, List<Rectangle> viewerRects, bool drawHintCard)
        {
            GraphicsState state = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.SetClip(visibleViewerRegion, CombineMode.Replace);

                // Clean calm dark slate surface — zero recursion, zero distracting text in split-screen
                using (SolidBrush bg = new SolidBrush(Color.FromArgb(18, 21, 28)))
                {
                    g.FillRegion(bg, visibleViewerRegion);
                }

                if (drawHintCard && viewerRects != null)
                {
                    for (int i = 0; i < viewerRects.Count; i++)
                    {
                        Rectangle r = viewerRects[i];
                        if (r.Width < 260 || r.Height < 140) continue;

                        float cardW = Math.Min(460f, r.Width - 40f);
                        float cardH = 104f;
                        float cx = r.Left + (r.Width - cardW) / 2f;
                        float cy = r.Top + (r.Height - cardH) / 2f;

                        using (GraphicsPath card = IconHelper.CreateRoundedRect(cx, cy, cardW, cardH, 14f))
                        using (SolidBrush cardFill = new SolidBrush(Color.FromArgb(26, 31, 42)))
                        using (Pen cardBorder = new Pen(Color.FromArgb(48, 60, 80), 1.5f))
                        {
                            g.FillPath(cardFill, card);
                            g.DrawPath(cardBorder, card);
                        }

                        using (Font titleFont = new Font("Segoe UI", 13f, FontStyle.Bold))
                        using (Font subFont = new Font("Segoe UI", 10f, FontStyle.Regular))
                        using (SolidBrush titleBrush = new SolidBrush(Color.FromArgb(226, 232, 240)))
                        using (SolidBrush subBrush = new SolidBrush(Color.FromArgb(148, 163, 184)))
                        using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        {
                            g.DrawString("Switch to your IDE or another display", titleFont, titleBrush,
                                new RectangleF(cx + 16, cy + 16, cardW - 32, 32), sf);
                            g.DrawString("Anti-loop shield is hiding this viewer window.\nYour code will appear here automatically.", subFont, subBrush,
                                new RectangleF(cx + 16, cy + 48, cardW - 32, 42), sf);
                        }
                    }
                }
            }
            finally
            {
                g.Restore(state);
            }
        }

        private static void DrawCursorOnGraphics(Graphics g, int originX, int originY)
        {
            NativeMethods.CURSORINFO pci;
            pci.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(NativeMethods.CURSORINFO));
            if (!NativeMethods.GetCursorInfo(out pci)) return;
            if ((pci.flags & NativeMethods.CURSOR_SHOWING) == 0 || pci.hCursor == IntPtr.Zero) return;

            int hotX = 0;
            int hotY = 0;
            NativeMethods.ICONINFO iconInfo;
            if (NativeMethods.GetIconInfo(pci.hCursor, out iconInfo))
            {
                hotX = iconInfo.xHotspot;
                hotY = iconInfo.yHotspot;
                if (iconInfo.hbmColor != IntPtr.Zero) NativeMethods.DeleteObject(iconInfo.hbmColor);
                if (iconInfo.hbmMask != IntPtr.Zero) NativeMethods.DeleteObject(iconInfo.hbmMask);
            }

            int drawX = pci.ptScreenPos.X - originX - hotX;
            int drawY = pci.ptScreenPos.Y - originY - hotY;

            IntPtr hdc = g.GetHdc();
            try
            {
                NativeMethods.DrawIconEx(hdc, drawX, drawY, pci.hCursor, 0, 0, 0, IntPtr.Zero, NativeMethods.DI_NORMAL);
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
        }

        private byte[] EncodeJpeg(Bitmap source, int maxWidth, long quality, out int outWidth, out int outHeight)
        {
            Bitmap toEncode = source;
            bool disposeScaled = false;

            if (maxWidth > 0 && source.Width > maxWidth)
            {
                int targetW = maxWidth;
                int targetH = (int)Math.Round(source.Height * (targetW / (double)source.Width));
                if (targetH < 1) targetH = 1;

                Bitmap scaled = new Bitmap(targetW, targetH, PixelFormat.Format24bppRgb);
                using (Graphics g = Graphics.FromImage(scaled))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.CompositingQuality = CompositingQuality.HighSpeed;
                    g.DrawImage(source, 0, 0, targetW, targetH);
                }
                toEncode = scaled;
                disposeScaled = true;
            }

            outWidth = toEncode.Width;
            outHeight = toEncode.Height;

            try
            {
                using (MemoryStream ms = new MemoryStream(131072))
                {
                    if (_jpegCodec != null)
                    {
                        using (EncoderParameters eps = new EncoderParameters(1))
                        {
                            eps.Param[0] = new EncoderParameter(Encoder.Quality, quality);
                            toEncode.Save(ms, _jpegCodec, eps);
                        }
                    }
                    else
                    {
                        toEncode.Save(ms, ImageFormat.Jpeg);
                    }
                    return ms.ToArray();
                }
            }
            finally
            {
                if (disposeScaled)
                    toEncode.Dispose();
            }
        }

        private static ImageCodecInfo FindJpegCodec()
        {
            ImageCodecInfo[] codecs = ImageCodecInfo.GetImageEncoders();
            for (int i = 0; i < codecs.Length; i++)
            {
                if (string.Equals(codecs[i].MimeType, "image/jpeg", StringComparison.OrdinalIgnoreCase))
                    return codecs[i];
            }
            return null;
        }
    }
}
