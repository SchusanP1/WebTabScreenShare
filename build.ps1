$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$Src = Join-Path $Root "src"
$Csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if (-not (Test-Path $Csc)) {
    throw "Windows .NET Framework 4.x C# compiler not found at $Csc"
}

# Generate a clean embedded .ico file using System.Drawing so all .exe files have crisp File Explorer icons
$IconPath = Join-Path $Root "src\app.ico"
Add-Type -AssemblyName System.Drawing
$bmp = New-Object System.Drawing.Bitmap(64, 64, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.Clear([System.Drawing.Color]::Transparent)

function New-RoundedPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

$bgPath = New-RoundedPath 4 4 56 56 15
$bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
    (New-Object System.Drawing.PointF(4, 4)),
    (New-Object System.Drawing.PointF(60, 60)),
    [System.Drawing.Color]::FromArgb(37, 99, 235),
    [System.Drawing.Color]::FromArgb(14, 165, 233))
$g.FillPath($bgBrush, $bgPath)

$monPath = New-RoundedPath 14 16 36 24 4.5
$whitePen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, 4.0)
$g.DrawPath($whitePen, $monPath)

$whitePen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
$whitePen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
$g.DrawLine($whitePen, 24, 47, 40, 47)

$dotBg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(17, 24, 39))
$dotFg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(34, 197, 94))
$g.FillEllipse($dotBg, 42, 11, 14, 14)
$g.FillEllipse($dotFg, 44, 13, 10, 10)

$ms = New-Object System.IO.MemoryStream
$bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
$pngBytes = $ms.ToArray()

$fs = [System.IO.File]::Create($IconPath)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([Int16]0)
$bw.Write([Int16]1)
$bw.Write([Int16]1)
$bw.Write([Byte]64)
$bw.Write([Byte]64)
$bw.Write([Byte]0)
$bw.Write([Byte]0)
$bw.Write([Int16]1)
$bw.Write([Int16]32)
$bw.Write([Int32]$pngBytes.Length)
$bw.Write([Int32]22)
$bw.Write($pngBytes)
$bw.Dispose()
$fs.Dispose()
$ms.Dispose()
$g.Dispose()
$bmp.Dispose()

$CommonRefs = @(
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll"
)

Write-Host "Compiling WebTabScreenShare.exe..."
& $Csc /nologo /target:winexe /optimize+ /platform:anycpu "/win32icon:$IconPath" `
    "/out:$(Join-Path $Root 'WebTabScreenShare.exe')" `
    @CommonRefs `
    (Join-Path $Src "NativeMethods.cs") `
    (Join-Path $Src "IconHelper.cs") `
    (Join-Path $Src "UiTheme.cs") `
    (Join-Path $Src "ScreenCapturer.cs") `
    (Join-Path $Src "LocalStreamServer.cs") `
    (Join-Path $Src "MainForm.cs") `
    (Join-Path $Src "Program.cs")
if ($LASTEXITCODE -ne 0) { throw "Failed to compile WebTabScreenShare.exe" }

Write-Host "Compiling Install.exe..."
& $Csc /nologo /target:winexe /optimize+ /platform:anycpu "/win32icon:$IconPath" `
    "/out:$(Join-Path $Root 'Install.exe')" `
    @CommonRefs `
    (Join-Path $Src "NativeMethods.cs") `
    (Join-Path $Src "IconHelper.cs") `
    (Join-Path $Src "UiTheme.cs") `
    (Join-Path $Src "InstallerCore.cs") `
    (Join-Path $Src "InstallApp.cs")
if ($LASTEXITCODE -ne 0) { throw "Failed to compile Install.exe" }

Write-Host "Compiling Uninstall.exe..."
& $Csc /nologo /target:winexe /optimize+ /platform:anycpu "/win32icon:$IconPath" `
    "/out:$(Join-Path $Root 'Uninstall.exe')" `
    @CommonRefs `
    (Join-Path $Src "NativeMethods.cs") `
    (Join-Path $Src "IconHelper.cs") `
    (Join-Path $Src "UiTheme.cs") `
    (Join-Path $Src "InstallerCore.cs") `
    (Join-Path $Src "UninstallApp.cs")
if ($LASTEXITCODE -ne 0) { throw "Failed to compile Uninstall.exe" }

Write-Host "Build complete!"
