# Makes real invoices in a throwaway copy of the program: items, the item search, customers, drafts, payments, PDF, delete and cancel, reports and logins.
param([string]$Shots)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\drive.ps1"
$folder = New-TestCopy 'ui-billing'
function Shot($name) { if ($Shots) { Start-Sleep -Milliseconds 300; $null = [Shot]::Save($p.Main, "$Shots\$name.png") } }
function DialogShot($name) { if ($Shots) { Start-Sleep -Milliseconds 300; $null = [Shot]::Save([IntPtr](Get-Window $p).Current.NativeWindowHandle, "$Shots\$name.png") } }
function Check($what, $ok) { if ($ok) { "ok    $what" } else { $script:failed = $true; "FAIL  $what" } }
function Shown($text) { [bool](Find-Control $p $text 'any') }
# Suggestions open only in the active window, so the program is brought to the front first. It is a window of this test's own program.
function Focus-Box($name) { $null = [Shot]::SetForegroundWindow($p.Main); Start-Sleep -Milliseconds 200; (Find-Control $p $name 'Edit').SetFocus(); Start-Sleep -Milliseconds 300 }
# Waits briefly for the suggestions to show, then reads them.
function Wait-Offered { for ($i = 0; $i -lt 10; $i++) { $o = @(Get-Offered); if ($o.Count) { return $o }; Start-Sleep -Milliseconds 200 }; @() }
# The suggestions open in a window of their own: the names offered there, read from this program's windows only.
function Get-Offered {
  $mine = New-Object System.Windows.Automation.PropertyCondition($UIA::ProcessIdProperty, $p.Id)
  $item = New-Object System.Windows.Automation.PropertyCondition($UIA::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
  $list = New-Object System.Windows.Automation.PropertyCondition($UIA::NameProperty, 'Suggestions')
  foreach ($w in $UIA::RootElement.FindAll('Children', $mine)) { foreach ($l in $w.FindAll('Descendants', $list)) { $l.FindAll('Descendants', $item) | ForEach-Object { $_.Current.Name } } }
}
$p = Start-App $folder
try {
  Set-Field $p 'Username' 'owner'; Set-Field $p 'Your name' 'Test Owner'; Set-Field $p 'Password, at least 8 characters' 'test steel 42'; Set-Field $p 'Password again' 'test steel 42'
  Invoke-Button $p 'Finish setup'; $null = Wait-Text $p '^Setup is complete'
  Invoke-Button $p 'I have written down the code'; Invoke-Button $p 'Go to sign in'; $null = Wait-Text $p '^Sign in$'
  Set-Field $p 'Username' 'owner'; Set-Field $p 'Password' 'test steel 42'; Invoke-Button $p 'Sign in'
  Check 'the home page opens' (Wait-Text $p '^No invoices yet')

  # Items: name, description and price first. Tax details sit below with defaults.
  Invoke-Button $p 'Items'; Invoke-Button $p 'Add item'; Start-Sleep -Milliseconds 500
  Check 'the item form has no drawing, sizes or pieces' (-not (Shown 'Use as quantity') -and -not (Shown 'Thickness (mm)') -and -not (Shown 'Pieces') -and (Get-Value $p 'GST %') -eq '18')
  Set-Field $p 'Item name' 'CNC laser cutting'; Set-Field $p 'Description, if any. Printed below the name.' 'Mild steel up to 6 mm'; Set-Field $p 'Price (₹)' '450'
  Set-Field $p 'GST %' ''; Invoke-Button $p 'Save item'; Check 'an item without GST is refused' (Wait-Text $p 'GST %: enter a number')
  Set-Field $p 'GST %' '18'; Set-Field $p 'Charged by' 'sheet'; Set-Field $p 'HSN or SAC' '998873'; DialogShot 'b1-item'; Invoke-Button $p 'Save item'; Start-Sleep -Milliseconds 600
  Check 'the item is listed with its new way of charging' ((Shown 'sheet') -and (Shown 'Mild steel up to 6 mm'))
  Invoke-Button $p 'Add item'; Start-Sleep -Milliseconds 500; Set-Field $p 'Item name' 'Bending'; Set-Field $p 'Price (₹)' '100'; Invoke-Button $p 'Save item'; Start-Sleep -Milliseconds 600
  Shot 'b2-items'

  # The invoice section: New bill and Saved invoices, both in view
  Invoke-Button $p 'Dashboard'; Invoke-Button $p 'New bill'
  $null = Wait-Text $p '^Invoice total$'; Check 'the new bill offers INV-01' ((Get-Value $p 'Invoice number') -eq 'INV-01')
  Check 'New bill and Saved invoices are both shown' ((Find-Control $p 'New bill' 'RadioButton') -and (Find-Control $p 'Saved invoices' 'RadioButton'))
  Invoke-Button $p 'Saved invoices'; Check 'Saved invoices opens' (Wait-Text $p '^No invoices match')
  (Find-Control $p 'New bill' 'RadioButton').GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Check 'and New bill comes back' (Wait-Text $p '^No items on this bill yet$')

  # The item search: everything on a click, narrowed by typing, the saved price filled in
  Focus-Box 'Item name'; Start-Sleep -Milliseconds 500
  $offered = Wait-Offered; Check 'clicking the item box shows every item without typing' ($offered -contains 'CNC laser cutting' -and $offered -contains 'Bending')
  Set-Field $p 'Item name' 'laser'; Start-Sleep -Milliseconds 400
  $offered = Wait-Offered; Check 'typing narrows the list' ($offered -contains 'CNC laser cutting' -and $offered -notcontains 'Bending')
  Send-Key $p 0x0D; Start-Sleep -Milliseconds 300
  Check 'choosing it fills the saved price' ((Get-Value $p 'Price for this bill (₹)') -eq '450' -and (Wait-Text $p '^Saved price ₹450\.00 for each sheet'))
  Set-Field $p 'Quantity' '2'; Set-Field $p 'Price for this bill (₹)' '400'; Invoke-Button $p 'Add to bill'; Start-Sleep -Milliseconds 300
  Check 'the item is on the bill at the price for this bill' ((Get-Value $p 'Line 1 item name') -eq 'CNC laser cutting' -and (Get-Value $p 'Line 1 price') -eq '400' -and (Get-Value $p 'Line 1 description') -eq 'Mild steel up to 6 mm' -and (Get-Value $p 'Line 1 HSN or SAC') -eq '998873')
  Check 'the search is cleared for the next item' ((Get-Value $p 'Item name') -eq '' -and (Get-Value $p 'Quantity') -eq '1')
  Focus-Box 'Item name'; Set-Field $p 'Item name' 'bend'; Start-Sleep -Milliseconds 400; Send-Key $p 0x0D; Start-Sleep -Milliseconds 300
  Set-Field $p 'Quantity' '3'; Send-Key $p 0x0D; Start-Sleep -Milliseconds 300
  Check 'searching again keeps the lines already added' ((Get-Value $p 'Line 2 item name') -eq 'Bending' -and (Get-Value $p 'Line 1 price') -eq '400' -and (Get-Value $p 'Line 2 quantity') -eq '3')
  Focus-Box 'Item name'; Set-Field $p 'Item name' 'Sheet supplied and bent'; Start-Sleep -Milliseconds 300
  Check 'a name not in the items is pointed out' (Wait-Text $p '^Not one of your saved items')
  Set-Field $p 'Quantity' '2'; Set-Field $p 'Price for this bill (₹)' '96.50'; Invoke-Button $p 'Add to bill'; Start-Sleep -Milliseconds 300
  # 800 + 300 + 193 = 1293.00, GST 232.74, total 1525.74, rounded to 1526
  Check 'the total adds up every line' (Wait-Text $p '^₹1,526\.00$')
  Check 'each line shows its amount' ((Shown '800.00') -and (Shown '193.00'))
  Set-Field $p 'Line 2 quantity' '4'; Check 'a quantity change shows at once' (Wait-Text $p '^₹1,644\.00$'); Set-Field $p 'Line 2 quantity' '3'; $null = Wait-Text $p '^₹1,526\.00$'
  Set-Field $p 'Line 1 price' '9x'; Check 'an unreadable price leaves that line out' (Wait-Text $p '^₹582\.00$'); Set-Field $p 'Line 1 price' '400'; $null = Wait-Text $p '^₹1,526\.00$'
  Invoke-Button $p 'Remove line 3 from this bill'; Check 'a line can be removed' ((Wait-Text $p '^₹1,298\.00$') -and -not (Find-Control $p 'Line 3 item name' 'Edit'))
  Focus-Box 'Item name'; Set-Field $p 'Item name' 'Sheet supplied and bent'; Set-Field $p 'Quantity' '2'; Set-Field $p 'Price for this bill (₹)' '96.50'; Invoke-Button $p 'Add to bill'; $null = Wait-Text $p '^₹1,526\.00$'

  # The customer, entered on the bill
  Invoke-Button $p 'Save invoice'; Check 'saving without a customer is refused' (Wait-Text $p '^Choose a customer')
  Invoke-Button $p 'Add new customer'; Start-Sleep -Milliseconds 500
  Set-Field $p 'Customer name' 'Sample Textile Machinery'; Set-Field $p 'Phone' '98765 43210'; Set-Field $p 'Email, if any' 'accounts@example.com'; Set-Field $p 'Address' 'Avinashi Road, Coimbatore'
  Shot 'b4-new-invoice'
  Invoke-Button $p 'Preview'; Start-Sleep -Milliseconds 700; Check 'the preview shows the paper' ((Find-Control $p 'Invoice page 1' 'Image') -ne $null); Invoke-Button $p 'Close this window'; Start-Sleep -Milliseconds 300
  Invoke-Button $p 'Dashboard'; Start-Sleep -Milliseconds 400; Invoke-Button $p 'Keep editing'; Check 'an unsaved bill is not lost by accident' (Wait-Text $p '^₹1,526\.00$')
  Invoke-Button $p 'Save invoice'; Check 'the invoice is saved' (Wait-Text $p '^INV-01$')
  Check 'with the new customer and the total' ((Shown 'Sample Textile Machinery') -and (Wait-Text $p '^₹1,526\.00$'))
  Shot 'b5-invoice'

  Invoke-Button $p 'Save as PDF'; Check 'the PDF is saved' ((Wait-Text $p '^Saved as') -and (Get-Item "$folder\invoices\26-27\INV-01.pdf").Length -gt 20000)
  Invoke-Button $p 'Record payment'; Start-Sleep -Milliseconds 500
  $amount = Find-Control $p 'Amount received (₹)' 'Edit'; Check 'the balance is offered' ($amount -and $amount.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value -eq '1526')
  Set-Field $p 'Amount received (₹)' '10000'; Invoke-Button $p 'Save payment'; Check 'too large a payment is refused' (Wait-Text $p 'is still due on this invoice')
  Set-Field $p 'Amount received (₹)' '500'; Select-Option $p 'Paid by' 'UPI'; DialogShot 'b6-payment'; Invoke-Button $p 'Save payment'
  Check 'the payment is recorded' ((Wait-Text $p '^Payment saved') -and (Shown 'Part paid')); Shot 'b7-paid'

  # Change it, then check it kept its number, and that the item's saved price did not change
  Invoke-Button $p 'Change invoice'; $null = Wait-Text $p '^Change INV-01$'
  Check 'the saved lines come back as they were' ((Get-Value $p 'Line 1 price') -eq '400' -and (Get-Value $p 'Line 3 item name') -eq 'Sheet supplied and bent' -and (Get-Value $p 'Line 1 description') -eq 'Mild steel up to 6 mm')
  Set-Field $p 'Line 1 quantity' '3'; Invoke-Button $p 'Save changes'; $null = Wait-Text $p '^INV-01$'
  # 1200 + 300 + 193 = 1693.00, GST 304.74, total 1997.74, rounded to 1998
  Check 'a change keeps the number and updates the total' (Wait-Text $p '^₹1,998\.00$')
  Invoke-Button $p 'Items'; Check 'the price on the bill did not change the saved item' ((Wait-Text $p '^450\.00$') -and -not (Shown '400.00'))

  # A draft, issued later; another invoice; then cancel the older and delete the newest
  Invoke-Button $p 'Invoices'; Select-Row $p 'INV-01'; Send-Key $p 0x0D; $null = Wait-Text $p '^Payments$'
  Invoke-Button $p 'Copy to a new invoice'; $null = Wait-Text $p '^Invoice total$'; Start-Sleep -Milliseconds 300; Set-Field $p 'Amount received (₹)' '10'; Invoke-Button $p 'Save as draft'; Check 'a draft cannot hold a payment' (Wait-Text $p '^A draft cannot hold a payment'); Set-Field $p 'Amount received (₹)' ''; Invoke-Button $p 'Save as draft'
  Check 'a draft has no number' (Wait-Text $p '^Draft invoice$')
  Invoke-Button $p 'Continue this draft'; $null = Wait-Text $p '^Change draft$'; Invoke-Button $p 'Save invoice'; Check 'the draft becomes INV-02' (Wait-Text $p '^INV-02$')
  Invoke-Button $p 'Save as PDF'; $null = Wait-Text $p '^Saved as'
  Invoke-Button $p 'Copy to a new invoice'; $null = Wait-Text $p '^Invoice total$'; Start-Sleep -Milliseconds 300; Invoke-Button $p 'Save invoice'; $null = Wait-Text $p '^INV-03$'
  Invoke-Button $p 'Save as PDF'; $null = Wait-Text $p '^Saved as'
  Invoke-Button $p 'Dashboard'; $null = Wait-Text $p '^Recent invoices'; Invoke-Button $p 'Invoices'; $null = Wait-Text $p '^3 invoices$'; Shot 'b9-list'
  Check 'each row has View and Edit' ((Find-Control $p 'View INV-01' 'Button') -and (Find-Control $p 'Edit INV-01' 'Button'))
  Check 'only the newest can be deleted; older ones are cancelled' ((Find-Control $p 'Delete INV-03' 'Button') -and -not (Find-Control $p 'Delete INV-02' 'Button') -and (Find-Control $p 'Cancel INV-02' 'Button'))
  Invoke-Button $p 'Edit INV-01'; Check 'Edit opens the invoice for changes' (Wait-Text $p '^Change INV-01$'); Invoke-Button $p 'Dashboard'; $null = Wait-Text $p '^Recent invoices'; Invoke-Button $p 'Invoices'; $null = Wait-Text $p '^3 invoices$'
  Invoke-Button $p 'Cancel INV-02'; Start-Sleep -Milliseconds 500; Invoke-Button $p 'Cancel this invoice'; Check 'cancelling needs a reason' (Wait-Text $p 'Enter the reason')
  Set-Field $p 'Reason' 'Made twice'; Invoke-Button $p 'Cancel this invoice'; Check 'the invoice is cancelled and its PDF removed' ((Wait-Text $p '^INV-02 cancelled, and its PDF removed') -and -not (Test-Path "$folder\invoices\26-27\INV-02.pdf"))
  Invoke-Button $p 'Delete INV-03'; Start-Sleep -Milliseconds 500
  Check 'the confirmation names the invoice' ((Wait-Text $p '^Are you sure you want to delete invoice INV-03\? This action will remove the invoice and its associated locally generated PDF\.') -and (Find-Control $p 'Confirm delete' 'Button'))
  DialogShot 'b8-delete'; Invoke-Button $p 'Cancel'; Start-Sleep -Milliseconds 400
  Check 'Cancel keeps the invoice and its PDF' ((Wait-Text $p '^3 invoices$') -and (Test-Path "$folder\invoices\26-27\INV-03.pdf"))
  Invoke-Button $p 'Delete INV-03'; Start-Sleep -Milliseconds 500; Invoke-Button $p 'Confirm delete'
  Check 'the invoice is deleted with its own PDF only' ((Wait-Text $p '^INV-03 deleted, and its PDF removed') -and (Wait-Text $p '^2 invoices$') -and -not (Test-Path "$folder\invoices\26-27\INV-03.pdf") -and (Test-Path "$folder\invoices\26-27\INV-01.pdf"))
  Check 'the cancelled INV-02 is now the newest, so it can be deleted' (Find-Control $p 'Delete INV-02' 'Button')

  Invoke-Button $p 'Show not fully paid'; Check 'the list can be narrowed' (Wait-Text $p '^1 invoice$'); Set-Field $p 'Total from (₹)' '50000'; Check 'and by amount' (Wait-Text $p '^No invoices match'); Set-Field $p 'Total from (₹)' ''; $null = Wait-Text $p '^1 invoice$'
  Select-Row $p 'INV-01'; Send-Key $p 0x0D; Check 'Enter opens an invoice' (Wait-Text $p '^₹1,998\.00$')
  Invoke-Button $p 'Dashboard'; Check 'the home page shows what is due' (Wait-Text $p '^₹1,498\.00$'); Shot 'b10-home'
  Invoke-Button $p 'Customers'; Shot 'b11-customers'; Select-Row $p 'Sample'; Invoke-Button $p 'Delete'; Start-Sleep -Milliseconds 400; Invoke-Button $p 'Delete'; Check 'a customer with invoices is kept' (Wait-Text $p 'has invoices and cannot be deleted')

  Set-Field $p 'Search name, phone, GSTIN or address' 'nobody'; Check 'customers can be searched' (Wait-Text $p '^No customers match'); Set-Field $p 'Search name, phone, GSTIN or address' ''

  # A bill paid at once, started from the customer, with a number of its own
  Invoke-Button $p 'Bill this customer'; $null = Wait-Text $p '^Invoice total$'; Start-Sleep -Milliseconds 400
  Check 'the customer is filled in, with their details and what they owe' ((Get-Value $p 'Choose customer') -eq 'Sample Textile Machinery' -and (Wait-Text $p '^Owes ₹1,498\.00 on earlier invoices$') -and (Shown 'accounts@example.com'))
  Check 'the deleted number is offered again' ((Get-Value $p 'Invoice number') -eq 'INV-03')
  Focus-Box 'Item name'; Set-Field $p 'Item name' 'Bending'; Start-Sleep -Milliseconds 400; Send-Key $p 0x0D; Start-Sleep -Milliseconds 300; Set-Field $p 'Quantity' '10'; Send-Key $p 0x0D; Start-Sleep -Milliseconds 300
  Set-Field $p 'Invoice number' 'INV-01'
  Invoke-Button $p 'Full amount'; Check 'the full amount can be filled in' ((Get-Value $p 'Amount received (₹)') -eq '1180')
  Invoke-Button $p 'Save invoice'; Check 'a used number is refused' (Wait-Text $p 'has already been used'); Set-Field $p 'Invoice number' 'INV-10'
  Invoke-Button $p 'Save invoice'; $null = Wait-Text $p '^INV-10$'; Check 'it is saved and paid in one step' (Wait-Text $p '^Paid$'); Shot 'b17-paid-at-once'
  (Find-Control $p 'Search' 'Edit').SetFocus(); Set-Field $p 'Search' 'INV-01'; Start-Sleep -Milliseconds 500; Send-Key $p 0x28, 0x0D; Check 'search opens an invoice' (Wait-Text $p '^₹1,998\.00$')

  Invoke-Button $p 'Reports'; Check 'the sales register adds up' (Wait-Text $p '^3,178\.00$'); Shot 'b12-register'
  foreach ($name in 'GST by rate', 'HSN and SAC summary', 'Monthly sales', 'Customer balances today', 'Payments received') { Select-Option $p 'Report' $name; Check "$name opens" (Wait-Text $p '^Total$') }
  Select-Option $p 'Report' 'GST by rate'; Shot 'b13-gst'

  Invoke-Button $p 'Settings'; Invoke-Button $p 'Users'; Start-Sleep -Milliseconds 300; Invoke-Button $p 'Add person'; Start-Sleep -Milliseconds 500
  Set-Field $p 'Name' 'Second Admin'; Set-Field $p 'Username' 'second'; Set-Field $p 'Password, at least 8 characters' 'second steel 42'; Invoke-Button $p 'Add person'
  Check 'another admin can be added' (Wait-Text $p 'can sign in now'); Shot 'b14-users'
  Invoke-Button $p 'Sign out'; $null = Wait-Text $p '^Sign in$'; Set-Field $p 'Username' 'second'; Set-Field $p 'Password' 'second steel 42'; Invoke-Button $p 'Sign in'
  Check 'and sees the same records' (Wait-Text $p '^₹1,498\.00$')
  Check 'the signed-in name is shown' ((Find-Control $p 'Second Admin' 'Button') -ne $null)
  $null = [Shot]::MoveWindow($p.Main, 60, 40, 1250, 750, $true); Invoke-Button $p 'Reports'; $null = Wait-Text $p '^3,178\.00$'; Shot 'b16-smallest-report'; Invoke-Button $p 'Dashboard'; $null = Wait-Text $p '^Recent invoices'; Invoke-Button $p 'New bill'; $null = Wait-Text $p '^Invoice total$'; Check 'the series goes on from the highest number' ((Get-Value $p 'Invoice number') -eq 'INV-11'); Shot 'b15-smallest'
  $null = $p.CloseMainWindow(); Check 'closing an untouched invoice does not ask' ($p.WaitForExit(8000))
  $p = Start-App $folder; $null = Wait-Text $p '^Sign in$'; Set-Field $p 'Username' 'owner'; Set-Field $p 'Password' 'test steel 42'; Invoke-Button $p 'Sign in'
  Check 'everything is there after a restart' (Wait-Text $p '^₹1,498\.00$')
  $null = $p.CloseMainWindow(); Check 'closes cleanly' ($p.WaitForExit(8000))
  Check 'only the requested PDF exists' (@(Get-ChildItem "$folder\invoices" -Recurse -File).Count -eq 1)
  Check 'no error log was written' (-not (Test-Path "$folder\logs"))
}
catch { "STOPPED at line $($_.InvocationInfo.ScriptLineNumber): $($_.Exception.Message)"; $failed = $true; Shot 'b-stopped' }
finally {
  if (Test-Path "$folder\logs") { Get-Content "$folder\logs\*" | Select-Object -First 15 }
  if (-not $p.HasExited) { $p.Kill(); $p.WaitForExit() }; Start-Sleep -Milliseconds 300; Remove-Item -Recurse -Force $folder
}
if ($failed) { exit 1 }
