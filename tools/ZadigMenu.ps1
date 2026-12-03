Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

$log = "$env:TEMP\zadig_menu.log"
Set-Content -Path $log -Value "=== menu ==="

$p = Get-Process | Where-Object { $_.MainWindowTitle -eq 'Zadig' } | Select-Object -First 1
$root = [System.Windows.Automation.AutomationElement]::RootElement
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $p.Id)
$win = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)

$condMenu = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::MenuItem)
$items = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condMenu)
Add-Content $log ("menuitems: " + $items.Count)

for ($i = 0; $i -lt $items.Count; $i++) {
    $el = $items.Item($i)
    Add-Content $log ("  " + $i + ": '" + $el.Current.Name + "' id=" + $el.Current.AutomationId)
}

# Expandir el menu Options
$options = $null
for ($i = 0; $i -lt $items.Count; $i++) {
    if ($items.Item($i).Current.Name -match 'Options|Opciones') { $options = $items.Item($i); break }
}

if (-not $options) { Add-Content $log "menu Options no encontrado"; exit 1 }

$expand = $options.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
$expand.Expand()
Start-Sleep -Milliseconds 500

$items2 = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condMenu)
Add-Content $log ("menuitems tras expandir: " + $items2.Count)

for ($i = 0; $i -lt $items2.Count; $i++) {
    $el = $items2.Item($i)
    Add-Content $log ("  * " + $i + ": '" + $el.Current.Name + "' id=" + $el.Current.AutomationId)
}
