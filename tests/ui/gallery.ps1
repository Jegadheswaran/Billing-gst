# Photographs every main screen with sample records, at the usual, the smallest and a large window size. Used to review the design.
param([Parameter(Mandatory)][string]$Shots, [string]$Only = '.', [string]$Sizes = 'usual,smallest,large', [switch]$Dashboard)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\drive.ps1"
$folder = New-TestCopy 'ui-gallery'
$env:DOTNET_ROOT = "$Root\.tools\dotnet"
# Started directly. The dotnet command would set itself up in the user's Windows profile.
& "$Root\build\bin\Billing.CrashProbe\Debug\net10.0\Billing.CrashProbe.exe" sample $folder
if ($LASTEXITCODE) { throw 'The sample records could not be made.' }
New-Item -ItemType Directory -Force $Shots | Out-Null
$script:size = 'usual'
function Shot($name) { if ("$name" -match $Only) { Start-Sleep -Milliseconds 650; $null = [Shot]::Save($script:main, "$Shots\$name-$script:size.png") } }
function DialogShot($name) { if ("$name" -match $Only) { Start-Sleep -Milliseconds 500; $null = [Shot]::Save([IntPtr](Get-Window $p).Current.NativeWindowHandle, "$Shots\$name.png") } }
$p = Start-App $folder
# Kept, because the process may later name a tooltip or menu as its main window.
$script:main = $p.Main
try {
  Shot 'login'
  Set-Field $p 'Username' 'owner'; Set-Field $p 'Password' 'test steel 42'; Invoke-Button $p 'Sign in'; $null = Wait-Text $p '^Recent invoices'
  foreach ($script:size in $Sizes.Split(',')) {
    if ($size -eq 'smallest') { $null = [Shot]::MoveWindow($script:main, 40, 30, 1250, 750, $true) }
    if ($size -eq 'large') { $null = [Shot]::MoveWindow($script:main, 0, 0, 1920, 1030, $true) }
    Start-Sleep -Milliseconds 400
    Invoke-Button $p 'Dashboard'; $null = Wait-Text $p '^Recent invoices'; Shot 'home'
    if ('dash' -match $Only -or $Dashboard) {
      Invoke-Button $p 'Period: FY 26-27'; Start-Sleep -Milliseconds 700; Shot 'dash-year'
      $chart = $UIA::FromHandle($script:main).FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.Name -like 'Billed and received.*' } | Select-Object -First 1
      # The tip, reached by keyboard as well as the pointer: the chart takes focus and the arrow keys move along it.
      try { $chart.SetFocus() } catch { 'The chart could not take the focus, so the tip photograph may be missing.' }; foreach ($k in 1..5) { $null = [Shot]::PostMessage($script:main, 0x100, [IntPtr]0x27, [IntPtr]::Zero); Start-Sleep -Milliseconds 80 }
      Shot 'dash-tip'
      $scroll = $UIA::FromHandle($script:main).FindAll('Descendants', (New-Object System.Windows.Automation.PropertyCondition($UIA::IsScrollPatternAvailableProperty, $true))) | Where-Object { $_.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern).Current.VerticallyScrollable } | Select-Object -First 1
      $scroll.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern).SetScrollPercent(-1, 100); Shot 'dash-lower'; $scroll.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern).SetScrollPercent(-1, 0)
      Invoke-Button $p 'Chart: Invoices'; Start-Sleep -Milliseconds 600; Shot 'dash-counts'; Invoke-Button $p 'Chart: Amounts'
      Invoke-Button $p 'Period: Today'; Start-Sleep -Milliseconds 700; Shot 'dash-today'
      Invoke-Button $p 'Period: 90 days'; Start-Sleep -Milliseconds 700; Shot 'dash-90'
      Invoke-Button $p 'Period: Custom'; Start-Sleep -Milliseconds 500; Set-Field $p 'From' '01-01-2025'; Set-Field $p 'To' '31-03-2025'; Invoke-Button $p 'Show this period'; Start-Sleep -Milliseconds 700; Shot 'dash-custom'
      Invoke-Button $p 'Period: This month'; Start-Sleep -Milliseconds 500
      # Menus open in windows of their own, so they are looked for among all of this program's windows.
      function Find-Like($like) {
        $mine = New-Object System.Windows.Automation.PropertyCondition($UIA::ProcessIdProperty, $p.Id)
        foreach ($w in $UIA::RootElement.FindAll('Children', $mine)) { $w.FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.Name -like $like } | Select-Object -First 1 }
      }
      function Press($element) { if (-not $element) { throw 'A menu closed before it could be used. Another window probably took the focus.' }; $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
      if ($size -eq 'usual') {
      Press (Find-Like 'Alerts*' | Select-Object -First 1); Start-Sleep -Milliseconds 600; [Shot]::Screen($script:main, "$Shots\dash-alerts-$script:size.png")
      Press (Find-Like '*overdue invoice*' | Select-Object -First 1); Start-Sleep -Milliseconds 800; Shot 'dash-alert-opened'
      Press (Find-Like 'Sample Admin' | Select-Object -First 1); Start-Sleep -Milliseconds 600; [Shot]::Screen($script:main, "$Shots\dash-account-$script:size.png")
      Press (Find-Like 'Change password' | Select-Object -First 1); Start-Sleep -Milliseconds 500; Invoke-Button $p 'Close'; Start-Sleep -Milliseconds 300
      }
    }
    if ($Dashboard) { continue } # the dashboard only, which needs no typing
    Invoke-Button $p 'New bill'; $null = Wait-Text $p '^No items on this bill yet$'; Start-Sleep -Milliseconds 300
    if ($size -eq 'usual') { Shot 'bill-empty' }
    (Find-Control $p 'Choose customer' 'Edit').SetFocus(); Start-Sleep -Milliseconds 400; if ($size -eq 'usual') { [Shot]::Screen($script:main, "$Shots\bill-customers-$script:size.png") }
    Set-Field $p 'Choose customer' 'Sample Tex'; Start-Sleep -Milliseconds 300; Send-Key $p 0x0D; Start-Sleep -Milliseconds 400
    (Find-Control $p 'Item name' 'Edit').SetFocus(); Start-Sleep -Milliseconds 400; if ($size -eq 'usual') { [Shot]::Screen($script:main, "$Shots\bill-items-$script:size.png") }
    Set-Field $p 'Item name' 'stainless'; Start-Sleep -Milliseconds 300; Send-Key $p 0x0D; Start-Sleep -Milliseconds 300; Set-Field $p 'Quantity' '146.5'; Send-Key $p 0x0D; Start-Sleep -Milliseconds 300
    (Find-Control $p 'Item name' 'Edit').SetFocus(); Set-Field $p 'Item name' 'cut to size'; Start-Sleep -Milliseconds 300; Send-Key $p 0x0D; Start-Sleep -Milliseconds 300; Set-Field $p 'Quantity' '4'; Send-Key $p 0x0D
    (Find-Control $p 'Item name' 'Edit').SetFocus(); Set-Field $p 'Item name' 'Sheet supplied and bent'; Set-Field $p 'Quantity' '2'; Set-Field $p 'Price for this bill (₹)' '96.50'; Invoke-Button $p 'Add to bill'
    Start-Sleep -Milliseconds 500; Shot 'bill'
    if ($size -eq 'usual') {
      Invoke-Button $p 'Preview'; Start-Sleep -Milliseconds 900; DialogShot 'preview'; Invoke-Button $p 'Close this window'; Start-Sleep -Milliseconds 300
      Invoke-Button $p 'Add new customer'; Start-Sleep -Milliseconds 500; Shot 'bill-new-customer'; Invoke-Button $p 'Customer: Existing customer'; Start-Sleep -Milliseconds 300
    }
    Invoke-Button $p 'Dashboard'; Start-Sleep -Milliseconds 500; Invoke-Button $p 'Leave without saving'; $null = Wait-Text $p '^Recent invoices'; Invoke-Button $p 'Invoices'; $null = Wait-Text $p '^1 to 50'; Start-Sleep -Milliseconds 400; Shot 'invoices'
    if ($size -eq 'usual') { $d = ((Get-Window $p).FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.Name -like 'Delete INV-*' } | Select-Object -First 1); if ($d) { $d.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Milliseconds 500; DialogShot 'delete-confirm'; Invoke-Button $p 'Cancel'; Start-Sleep -Milliseconds 300 } }
    Select-Row $p 'Part paid|Unpaid|Overdue'; Send-Key $p 0x0D; $null = Wait-Text $p '^Payments$'; Shot 'invoice'
    if ($size -eq 'usual') { Invoke-Button $p 'Record payment'; Start-Sleep -Milliseconds 500; DialogShot 'payment'; Invoke-Button $p 'Close'; Start-Sleep -Milliseconds 300 }
    Invoke-Button $p 'Customers'; $null = Wait-Text $p '^Latest invoices'; Shot 'customers'
    Invoke-Button $p 'Items'; $null = Wait-Text $p '^Charged by$'; Shot 'items'
    if ($size -eq 'usual') { Invoke-Button $p 'Add item'; Start-Sleep -Milliseconds 500; DialogShot 'item-form'; Invoke-Button $p 'Close'; Start-Sleep -Milliseconds 300 }
    Invoke-Button $p 'Reports'; $null = Wait-Text $p '^Total$'; Shot 'reports'
    Invoke-Button $p 'Settings'; $null = Wait-Text $p '^Company details$'; Shot 'settings'
  }
  'photographed'
}
catch { "STOPPED at line $($_.InvocationInfo.ScriptLineNumber): $($_.Exception.Message)"; "minimised: $((Get-Window $p).GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Current.WindowVisualState)"; $failed = $true; Shot 'stopped' }
finally {
  if (Test-Path "$folder\logs") { Get-Content "$folder\logs\*" | Select-Object -First 25 }
  if (-not $p.HasExited) { $p.Kill(); $p.WaitForExit() }; Start-Sleep -Milliseconds 300; Remove-Item -Recurse -Force $folder
}
if ($failed) { exit 1 }
