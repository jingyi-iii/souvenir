param(
    [int]$Width = 1180,
    [int]$Height = 730,
    [string]$OutFile,
    [string]$ProcessName = "Souvenir"
)

Add-Type -AssemblyName System.Drawing

Add-Type @"
using System;
using System.Runtime.InteropServices;
public class PreviewWin {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
}
"@

# PER_MONITOR_AWARE_V2 so that window sizes below are treated as physical pixels
[PreviewWin]::SetProcessDpiAwarenessContext([IntPtr](-4)) | Out-Null

$proc = Get-Process -Name $ProcessName -ErrorAction Stop | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $proc) { throw "no window for $ProcessName" }

$h = $proc.MainWindowHandle
[PreviewWin]::ShowWindow($h, 9) | Out-Null
[PreviewWin]::SetForegroundWindow($h) | Out-Null

$scale = [PreviewWin]::GetDpiForWindow($h) / 96.0
$pxWidth = [int]($Width * $scale)
$pxHeight = [int]($Height * $scale)

[PreviewWin]::SetWindowPos($h, [IntPtr]::Zero, 10, 10, $pxWidth, $pxHeight, 0x0004) | Out-Null
Start-Sleep -Milliseconds 1500

$r = New-Object PreviewWin+RECT
[PreviewWin]::GetWindowRect($h, [ref]$r) | Out-Null
$w = $r.Right - $r.Left
$ht = $r.Bottom - $r.Top

$bmp = New-Object System.Drawing.Bitmap $w, $ht
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
$ok = [PreviewWin]::PrintWindow($h, $hdc, 2)
$g.ReleaseHdc($hdc)

if (-not $ok) {
    $g.CopyFromScreen($r.Left, $r.Top, 0, 0, $bmp.Size)
}

$dir = Split-Path -Parent $OutFile
if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }
$bmp.Save($OutFile, [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()

$dipW = [math]::Round($w / $scale)
$dipH = [math]::Round($ht / $scale)
"saved $OutFile  requested ${Width}x${Height} DIP -> actual ${dipW}x${dipH} DIP ($w x $ht px, scale $scale)"
