# Helpers that operate the real application window through Windows UI Automation, as a screen reader would.
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
if (-not ('Shot' -as [type])) {
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System; using System.Drawing; using System.Runtime.InteropServices;
public static class Shot {
  [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
  [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr c);
  [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int hgt, bool repaint);
  [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint message, IntPtr w, IntPtr l);
  public static void Aware() { SetProcessDpiAwarenessContext(new IntPtr(-4)); }
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  /// <summary>What is on the screen over the window, so that open menus are included.</summary>
  public static void Screen(IntPtr h, string file) {
    RECT r; GetWindowRect(h, out r);
    using (var b = new Bitmap(r.R - r.L, r.B - r.T)) { using (var g = Graphics.FromImage(b)) g.CopyFromScreen(r.L, r.T, 0, 0, b.Size); b.Save(file); }
  }
  public static string Save(IntPtr h, string file) {
    RECT r; GetWindowRect(h, out r);
    using (var b = new Bitmap(r.R - r.L, r.B - r.T)) { using (var g = Graphics.FromImage(b)) { var dc = g.GetHdc(); PrintWindow(h, dc, 2); g.ReleaseHdc(dc); }
      b.Save(file); return b.Width + "x" + b.Height + " dpi " + GetDpiForWindow(h); }
  }
}
'@
}
[Shot]::Aware()
$UIA = [System.Windows.Automation.AutomationElement]
$Root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)

# Copies the built program into a throwaway folder that has its own data marker.
function New-TestCopy([string]$name, [string]$source = "$Root\build\publish") {
  $folder = "$Root\tests\.work\$name"
  if (Test-Path $folder) { Remove-Item -Recurse -Force $folder }
  New-Item -ItemType Directory -Force $folder | Out-Null
  Copy-Item "$source\*" $folder -Recurse
  Set-Content "$folder\gst-billing.root" 'test data'
  $folder
}
function Start-App([string]$folder) {
  $p = Start-Process "$folder\GstBilling.exe" -PassThru; $null = $p.Handle # keeps the exit code readable
  # The loading picture is a window too, so wait for the one with the program's title.
  for ($i = 0; $i -lt 100 -and -not $p.HasExited -and $p.MainWindowTitle -ne 'GST Billing'; $i++) { Start-Sleep -Milliseconds 100; $p.Refresh() }
  if ($p.HasExited) { throw "The program closed by itself with code $($p.ExitCode)." }
  if ($p.MainWindowTitle -ne 'GST Billing') { throw 'The window did not open.' }
  Start-Sleep -Milliseconds 500
  # Kept: a tooltip or menu of the program can later be reported as its main window.
  $p | Add-Member NoteProperty Main $p.MainWindowHandle
  $p
}
# The open dialog when there is one, otherwise the main window
function Get-Window($p) {
  $p.Refresh(); $main = $UIA::FromHandle($p.Main)
  # Another program, such as a full-screen video, can minimise this window. A minimised window hides its dialogs and photographs as a bare title bar.
  $state = $main.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
  if ($state.Current.WindowVisualState -eq 'Minimized') { $state.SetWindowVisualState('Normal'); Start-Sleep -Milliseconds 300 }
  $open = $main.FindAll('Children', (New-Object System.Windows.Automation.PropertyCondition($UIA::ControlTypeProperty, [System.Windows.Automation.ControlType]::Window))) | Where-Object { $_.Current.ClassName -ne 'Popup' } | Select-Object -First 1
  if (-not $open) {
    # A window of the program's own that has no owner, such as the print preview. Menus and tips are left out.
    $mine = New-Object System.Windows.Automation.PropertyCondition($UIA::ProcessIdProperty, $p.Id)
    $open = $UIA::RootElement.FindAll('Children', $mine) | Where-Object { $_.Current.NativeWindowHandle -ne [int]$p.Main -and $_.Current.ClassName -ne 'Popup' -and $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::Window } | Select-Object -First 1
  }
  if ($open) { $open } else { $main }
}
# Keys are posted to this program's own window, so they can never reach another program.
function Send-Key($p, [int[]]$keys) { foreach ($key in $keys) { $null = [Shot]::PostMessage($p.Main, 0x100, [IntPtr]$key, [IntPtr]::Zero); Start-Sleep -Milliseconds 60; $null = [Shot]::PostMessage($p.Main, 0x101, [IntPtr]$key, [IntPtr]::Zero); Start-Sleep -Milliseconds 120 } }
function Select-Option($p, [string]$label, [string]$option) {
  $combo = Find-Control $p $label 'ComboBox'
  if (-not $combo) { throw "No list named $label" }
  $expand = $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern); $expand.Expand(); Start-Sleep -Milliseconds 200
  $item = $combo.FindAll('Descendants', (New-Object System.Windows.Automation.PropertyCondition($UIA::NameProperty, $option))) | Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.ListItem' } | Select-Object -First 1
  if (-not $item) { throw "$label has no $option" }
  $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); $expand.Collapse(); Start-Sleep -Milliseconds 100
}
function Get-Value($p, [string]$label) { (Find-Control $p $label 'Edit').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value }
function Select-Row($p, [string]$pattern) {
  $row = (Get-Window $p).FindAll('Descendants', (New-Object System.Windows.Automation.PropertyCondition($UIA::ControlTypeProperty, [System.Windows.Automation.ControlType]::DataItem))) | Where-Object { $_.Current.Name -match $pattern } | Select-Object -First 1
  if (-not $row) { throw "No row like $pattern" }
  $row.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
  # The cells take the keyboard, not the row.
  $row.FindAll('Children', [System.Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.IsKeyboardFocusable } | Select-Object -First 1 | ForEach-Object { $_.SetFocus() }; Start-Sleep -Milliseconds 150
}
# A dialog can close while it is being searched. Only the search is repeated; if the program itself has gone, the last try still fails.
function Find-Named($p, [string]$name) {
  for ($i = 1; ; $i++) {
    try { return (Get-Window $p).FindAll('Descendants', (New-Object System.Windows.Automation.PropertyCondition($UIA::NameProperty, $name))) }
    catch { if ($i -ge 4 -or $p.HasExited) { throw }; Start-Sleep -Milliseconds 250 }
  }
}
function Find-Control($p, [string]$name, [string]$type) {
  $all = (Find-Named $p $name)
  $all | Where-Object { -not $_.Current.IsOffscreen -or $type -eq 'any' } | Where-Object { -not $type -or $type -eq 'any' -or $_.Current.ControlType.ProgrammaticName -eq "ControlType.$type" } | Select-Object -First 1
}
function Set-Field($p, [string]$label, [string]$value) {
  $c = (Find-Named $p $label) | Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Edit' } | Select-Object -First 1
  if (-not $c) { throw "No field named $label" }
  $c.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($value)
}
function Invoke-Button($p, [string]$name) {
  $c = (Find-Named $p $name) | Where-Object { $_.Current.ControlType.ProgrammaticName -in 'ControlType.Button', 'ControlType.CheckBox', 'ControlType.RadioButton' } | Select-Object -First 1
  if (-not $c) { throw "No button named $name" }
  if (-not $c.Current.IsEnabled) { throw "$name is disabled" }
  $x = $null
  if ($c.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$x)) { $x.Invoke() }
  elseif ($c.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$x)) { $x.Toggle() }
  else { $c.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
}
function Get-Texts($p) {
  $cache = New-Object System.Windows.Automation.CacheRequest; $cache.Add($UIA::NameProperty); $cache.Add($UIA::IsOffscreenProperty)
  $window = Get-Window $p; $active = $cache.Activate()
  try { $found = $window.FindAll('Descendants', (New-Object System.Windows.Automation.PropertyCondition($UIA::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text))) } finally { $active.Dispose() }
  $found | Where-Object { -not $_.Cached.IsOffscreen } | ForEach-Object { $_.Cached.Name }
}
function Wait-Text($p, [string]$pattern, [int]$seconds = 10) {
  for ($i = 0; $i -lt $seconds * 5; $i++) { $t = Get-Texts $p | Where-Object { $_ -match $pattern } | Select-Object -First 1; if ($t) { return $t }; Start-Sleep -Milliseconds 200 }
  throw "The text '$pattern' did not appear. Shown: $((Get-Texts $p) -join ' | ')"
}
