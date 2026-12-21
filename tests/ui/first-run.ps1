# Drives setup, sign-in, password recovery, numbering, backup and the missing-database screen in the real program.
param([string]$Shots, [string]$Source)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\drive.ps1"
$folder = if ($Source) { New-TestCopy 'ui-first-run' $Source } else { New-TestCopy 'ui-first-run' }
function Shot($name) { if ($Shots) { Start-Sleep -Milliseconds 250; "$name $([Shot]::Save($p.Main, "$Shots\$name.png"))" } }
function Check($what, $ok) { if ($ok) { "ok    $what" } else { $script:failed = $true; "FAIL  $what" } }
$p = Start-App $folder
try {
  Check 'first start shows setup' (Wait-Text $p '^Set up GST Billing')
  Check 'the state is readable' ((Find-Control $p 'State' 'ComboBox').GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()[0].Current.Name -eq 'Tamil Nadu')
  Shot '1-setup'
  Set-Field $p 'Company name' 'Example Traders'; Set-Field $p 'Username' 'owner'; Set-Field $p 'Your name' 'Test Owner'
  Set-Field $p 'Password, at least 8 characters' 'test steel 42'; Set-Field $p 'Password again' 'different'
  Invoke-Button $p 'Finish setup'; Check 'different passwords are refused' (Wait-Text $p 'two passwords are different')
  Set-Field $p 'Password again' 'test steel 42'; Set-Field $p 'GSTIN' '33ABCDE1243F1Z7'
  Invoke-Button $p 'Finish setup'; Check 'a mistyped GSTIN is refused' (Wait-Text $p 'typing mistake')
  Check 'nothing was created yet' (-not (Test-Path "$folder\database\*.db"))
  Set-Field $p 'GSTIN' '33ABCDE1234F1Z7'; Invoke-Button $p 'Finish setup'
  Check 'setup finishes' (Wait-Text $p '^Setup is complete')
  $code = (Find-Control $p 'Recovery code' 'Edit').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
  Check 'a recovery code is shown' ($code -match '^([A-Z2-9]{4}-){4}[A-Z2-9]{4}$')
  Shot '2-code'
  $blocked = $false; try { Invoke-Button $p 'Go to sign in' } catch { $blocked = $true }
  Check 'cannot continue before confirming the code' $blocked
  Invoke-Button $p 'I have written down the code'; Invoke-Button $p 'Go to sign in'

  Check 'sign-in appears' (Wait-Text $p '^Sign in$')
  Shot '3-login'
  $null = [Shot]::MoveWindow($p.Main, 60, 40, 1250, 750, $true); Shot '3b-login-smallest'
  $null = [Shot]::MoveWindow($p.Main, 0, 0, 1900, 1010, $true); Shot '3c-login-large'
  $null = [Shot]::MoveWindow($p.Main, 200, 60, 1400, 900, $true)
  Set-Field $p 'Username' 'owner'; Set-Field $p 'Password' 'wrong'; Invoke-Button $p 'Sign in'
  Check 'a wrong password is refused' (Wait-Text $p 'not correct')
  Shot '4-login-error'
  Invoke-Button $p 'Forgot password?'; Set-Field $p 'Username' 'owner'; Set-Field $p 'Recovery code' $code; Set-Field $p 'New password, at least 8 characters' 'new steel 4242'
  Shot '5-recovery'
  Invoke-Button $p 'Reset password'; Check 'the recovery code resets the password' (Wait-Text $p '^Password changed')
  Invoke-Button $p 'I have written down the code'; Invoke-Button $p 'Go to sign in'; $null = Wait-Text $p '^Sign in$'
  Set-Field $p 'Username' 'owner'; Set-Field $p 'Password' 'new steel 4242'; Invoke-Button $p 'Sign in'
  Check 'sign-in with the new password' (Wait-Text $p '^No invoices yet')
  Invoke-Button $p 'Settings'; $null = Wait-Text $p '^Company details$'
  Shot '6-company'
  Set-Field $p 'Prefix' 'abc'; Set-Field $p 'Next number' '118'
  Check 'number preview follows typing' (Find-Control $p 'The next invoice will be ABC-118' 'any')
  Invoke-Button $p 'Save numbering'; Check 'numbering saves' (Wait-Text $p '^Numbering saved')
  Set-Field $p 'Bank and branch' 'Test Bank'; Invoke-Button $p 'Save company details'; Check 'company details save' (Wait-Text $p '^Company details saved')
  Invoke-Button $p 'Backups'; $null = Wait-Text $p 'A backup is made every day'
  Invoke-Button $p 'Back up now'; Check 'backup is made' (Wait-Text $p '^Backup saved as'); Check 'and the top bar says so' (Wait-Text $p '^Last backup today')
  Shot '7-backups'
  $second = Start-Process "$folder\GstBilling.exe" -PassThru
  Check 'a second copy closes itself' ($second.WaitForExit(8000))
  Invoke-Button $p 'Sign out'; Check 'sign out' (Wait-Text $p '^Sign in$')
  $null = $p.CloseMainWindow(); Check 'closes cleanly' ($p.WaitForExit(8000) -and $p.ExitCode -eq 0)

  Check 'closing makes the daily backup' (@(Get-ChildItem "$folder\backups\*-daily.skbackup").Count -eq 1)
  Move-Item "$folder\database\gst-billing.db" "$folder\database\away.db"
  $p = Start-App $folder
  Check 'a missing database is reported, not replaced' ((Wait-Text $p 'database is missing') -and -not (Test-Path "$folder\database\gst-billing.db"))
  Shot '8-missing'
  $null = $p.CloseMainWindow(); Check 'the missing database window closes' ($p.WaitForExit(8000))

  # Holding the lock imitates a copy that has closed its window but is still finishing its backup
  $lock = New-Object System.Threading.Mutex($true, 'Local\GstBilling.7D0B6A52')
  $p = Start-Process "$folder\GstBilling.exe" -PassThru; $null = $p.Handle; Start-Sleep -Seconds 2; $p.Refresh()
  Check 'reopening waits for a copy that is still closing' (-not $p.HasExited -and $p.MainWindowTitle -ne 'GST Billing')
  $lock.ReleaseMutex(); $lock.Dispose()
  for ($i = 0; $i -lt 50 -and -not $p.HasExited -and $p.MainWindowTitle -ne 'GST Billing'; $i++) { Start-Sleep -Milliseconds 100; $p.Refresh() }
  Check 'and then opens' ($p.MainWindowTitle -eq 'GST Billing')
  Start-Sleep -Milliseconds 500; $null = $p.CloseMainWindow(); Check 'and closes' ($p.WaitForExit(8000))

  Set-Content "$folder\database\gst-billing.db" '{"users":[]}'
  $before = (Get-FileHash "$folder\database\gst-billing.db").Hash
  $p = Start-App $folder
  $shown = (Get-Window $p).FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name }
  Check 'a foreign database is refused with a message' ("$shown" -match 'is not a GST Billing database. It has not been changed')
  Check 'and is unchanged' ((Get-FileHash "$folder\database\gst-billing.db").Hash -eq $before)
  if ($p.HasExited) { "      the program had already closed with code $($p.ExitCode)" } else { $null = $p.CloseMainWindow() }
  Check 'and the program closes' ($p.WaitForExit(8000))
  Check 'no error log was written' (-not (Test-Path "$folder\logs"))
}
finally { if (-not $p.HasExited) { $p.Kill(); $p.WaitForExit() }; Start-Sleep -Milliseconds 300; Remove-Item -Recurse -Force $folder }
if ($failed) { exit 1 }
