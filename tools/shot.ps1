param(
    [string]$Nav = "",
    [string]$Out = ""
)

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type -Namespace W -Name U -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool PrintWindow(System.IntPtr h, System.IntPtr dc, uint f);
[DllImport("user32.dll")] public static extern bool GetWindowRect(System.IntPtr h, out RECT r);
[StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
'@ -UsingNamespace System.Runtime.InteropServices 2>$null

$proc = Get-Process | Where-Object { $_.ProcessName -eq '未知伤亡启动器' } | Select-Object -First 1
if (-not $proc) { Write-Output "no-process"; exit 1 }

$AE = [System.Windows.Automation.AutomationElement]
$cond = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $proc.Id)
$win = $AE::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
if (-not $win) { Write-Output "no-window"; exit 1 }

if ($Nav) {
    $c1 = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::RadioButton)
    $c2 = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $Nav)
    $and = New-Object System.Windows.Automation.AndCondition($c1, $c2)
    $btn = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $and)
    if ($btn) {
        $pat = $btn.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
        $pat.Select()
        Start-Sleep -Milliseconds 1200
        Write-Output "nav-ok:$Nav"
    }
    else {
        $all = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, $c1)
        $names = @()
        foreach ($e in $all) { $names += $e.Current.Name }
        Write-Output ("nav-missing:{0} available:{1}" -f $Nav, ($names -join "|"))
        exit 2
    }
}

if (-not $Out) { exit 0 }

$h = $proc.MainWindowHandle
$r = New-Object W.U+RECT
[void][W.U]::GetWindowRect($h, [ref]$r)
$w = $r.Right - $r.Left; $hh = $r.Bottom - $r.Top
$bmp = New-Object System.Drawing.Bitmap($w, $hh)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$dc = $g.GetHdc()
[void][W.U]::PrintWindow($h, $dc, 2)
$g.ReleaseHdc($dc)
$g.Dispose()
New-Item -ItemType Directory -Force -Path (Split-Path $Out) | Out-Null
$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
Write-Output "saved:$Out"
