param([string]$Exe, [string]$Out, [string]$Prefix)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type -TypeDefinition 'using System.Runtime.InteropServices; public static class Dpi { [DllImport("user32.dll")] public static extern bool SetProcessDPIAware(); }'
[Dpi]::SetProcessDPIAware() | Out-Null
New-Item -ItemType Directory -Force $Out | Out-Null
$A = [System.Windows.Automation.AutomationElement]
$Scope = [System.Windows.Automation.TreeScope]
$proc = Start-Process -FilePath (Resolve-Path $Exe) -PassThru
$win = $null
for ($i = 0; $i -lt 120 -and -not $win; $i++) {
    Start-Sleep -Milliseconds 500
    $win = $A::RootElement.FindFirst($Scope::Children, (New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $proc.Id)))
}
if (-not $win) { throw "Harness window not found" }
Start-Sleep 3
function Find($name) { $win.FindFirst($Scope::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $name))) }
function Shot($file) {
    Start-Sleep 2
    $r = $win.Current.BoundingRectangle
    $bmp = New-Object System.Drawing.Bitmap([int]$r.Width, [int]$r.Height)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen([int]$r.X, [int]$r.Y, 0, 0, $bmp.Size)
    $bmp.Save((Join-Path $Out $file), [System.Drawing.Imaging.ImageFormat]::Png)
    Write-Host "Saved $file $($r.Width)x$($r.Height)"
}
$transform = $win.GetCurrentPattern([System.Windows.Automation.TransformPattern]::Pattern)
$transform.Move(0, 0)
$transform.Resize(380, 760)
(Find "Sample import").GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
Shot "$Prefix-light.png"
$all = $win.FindAll($Scope::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::IsScrollPatternAvailableProperty, $true)))
Write-Host "Scrollables: $($all.Count)"
if ($all.Count -gt 1) {
    $inner = $all[$all.Count - 1].GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
    if ($inner.Current.VerticallyScrollable) {
        $inner.SetScrollPercent(-1, 100)
        Shot "$Prefix-light-list-bottom.png"
        $inner.SetScrollPercent(-1, 0)
    }
}
$scrollable = $win.FindFirst($Scope::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::IsScrollPatternAvailableProperty, $true)))
if ($scrollable) {
    $scroll = $scrollable.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
    if ($scroll.Current.VerticallyScrollable) {
        $scroll.SetScrollPercent(-1, 100)
        Shot "$Prefix-light-bottom.png"
        $scroll.SetScrollPercent(-1, 0)
    }
}
(Find "Dark theme").GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
Shot "$Prefix-dark.png"
Stop-Process -Id $proc.Id
