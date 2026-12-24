param(
    [Parameter(Mandatory = $true)][string]$OutFile,
    [string]$ProcessName = "Souvenir",
    [string]$Mode = "print"
)

Add-Type -AssemblyName System.Drawing

Add-Type @"
using System;
using System.Runtime.InteropServices;
public class WinCap {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
}
"@

[WinCap]::SetProcessDPIAware() | Out-Null

$proc = Get-Process -Name $ProcessName -ErrorAction Stop | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $proc) { throw "no window for $ProcessName" }

$h = $proc.MainWindowHandle
[WinCap]::ShowWindow($h, 9) | Out-Null
[WinCap]::SetForegroundWindow($h) | Out-Null
Start-Sleep -Milliseconds 800

$r = New-Object WinCap+RECT
[WinCap]::GetWindowRect($h, [ref]$r) | Out-Null
$w = $r.Right - $r.Left
$ht = $r.Bottom - $r.Top
if ($w -le 0 -or $ht -le 0) { throw "bad window rect $w x $ht" }

function Test-Black([System.Drawing.Bitmap]$b) {
    $dark = 0
    $total = 0
    for ($x = 0; $x -lt $b.Width; $x += 17) {
        for ($y = 0; $y -lt $b.Height; $y += 17) {
            $c = $b.GetPixel($x, $y)
            if (($c.R + $c.G + $c.B) -lt 12) { $dark++ }
            $total++
        }
    }
    return ($total -gt 0 -and ($dark / $total) -gt 0.985)
}

$bmp = New-Object System.Drawing.Bitmap $w, $ht
$g = [System.Drawing.Graphics]::FromImage($bmp)

if ($Mode -eq "screen") {
    $mode = "copyfromscreen"
    $g.CopyFromScreen($r.Left, $r.Top, 0, 0, $bmp.Size)
}
else {
    $hdc = $g.GetHdc()
    $ok = [WinCap]::PrintWindow($h, $hdc, 2)
    $g.ReleaseHdc($hdc)
    $mode = "printwindow"

    if (-not $ok -or (Test-Black $bmp)) {
        $g.CopyFromScreen($r.Left, $r.Top, 0, 0, $bmp.Size)
        $mode = "copyfromscreen"
    }
}

$dir = Split-Path -Parent $OutFile
if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }
$bmp.Save($OutFile, [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
"saved $OutFile ($w x $ht, $mode)"
