$ErrorActionPreference='Stop'
$testAppId='app-' + [IO.Path]::GetFileName([Diagnostics.Process]::GetCurrentProcess().MainModule.FileName)
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Windows.Forms
function Wait-ForUI($ms) {
    $watch=[Diagnostics.Stopwatch]::StartNew()
    while ($watch.ElapsedMilliseconds -lt $ms) {
        [System.Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 20
    }
}
$element=[System.Windows.Automation.AutomationElement]
$root=$element::RootElement
function Find-TopWindow($property,$value) {
    $root.FindFirst([System.Windows.Automation.TreeScope]::Children,[System.Windows.Automation.PropertyCondition]::new($property,$value))
}
function Test-Overflow {
    $popup=Find-TopWindow $element::ClassNameProperty 'TopLevelWindowForOverflowXamlIsland'
    return ($null -ne $popup -and !$popup.Current.IsOffscreen)
}
function Invoke-DockButton($name,$property=$element::NameProperty) {
    $button=$window.FindFirst([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.PropertyCondition]::new($property,$name))
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-ForUI 750
}
function Invoke-DockMenuItem($name) {
    $windows=$root.FindAll([System.Windows.Automation.TreeScope]::Children,[System.Windows.Automation.PropertyCondition]::new($element::ProcessIdProperty,$process.Id))
    foreach ($top in $windows) {
        $item=$top.FindFirst([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.PropertyCondition]::new($element::NameProperty,$name))
        if ($item) {
            $item.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            return
        }
    }
    throw "Missing menu item $name"
}
if (Test-Overflow) { throw 'Close the overflow before running this test.' }
if (Get-Process ResDock -ErrorAction SilentlyContinue) { throw 'Exit the dock before running this test.' }
$process=Start-Process "$PSScriptRoot\bin\Release\net10.0-windows\ResDock.exe" -PassThru
try {
    Wait-ForUI 1500
    $window=Find-TopWindow $element::ProcessIdProperty $process.Id
    Invoke-DockButton 'Hidden icons'
    if (!(Test-Overflow)) { throw 'Overflow failed to open' }
    'PASS dock opened Explorer overflow'
    Invoke-DockButton 'Hidden icons'
    if (Test-Overflow) { throw 'Overflow failed to close' }
    'PASS dock closed Explorer overflow'

    $one=[System.Windows.Forms.Form]::new()
    $two=[System.Windows.Forms.Form]::new()
    try {
        $one.Text="ResDock test A $PID"
        $two.Text="ResDock test B $PID"
        $one.Show()
        $two.Show()
        [System.Windows.Forms.Application]::DoEvents()
        Wait-ForUI 2100
        Invoke-DockButton $testAppId $element::AutomationIdProperty
        Invoke-DockMenuItem $one.Text
        Wait-ForUI 350
        [System.Windows.Forms.Application]::DoEvents()
        if ([System.Windows.Forms.Form]::ActiveForm -ne $one) { throw 'Switch failed' }
        'PASS grouped window selection'
        $two.Close()
        $one.Activate()
        Wait-ForUI 2100
        Invoke-DockButton $testAppId $element::AutomationIdProperty
        [System.Windows.Forms.Application]::DoEvents()
        if ($one.WindowState -ne 'Minimized') { throw 'Minimize failed' }
        'PASS minimize'
        Invoke-DockButton $testAppId $element::AutomationIdProperty
        [System.Windows.Forms.Application]::DoEvents()
        if ($one.WindowState -ne 'Normal') { throw 'Restore failed' }
        'PASS restore'
    } finally {
        $one.Dispose()
        $two.Dispose()
    }
    Invoke-DockButton 'ResDock menu'
    Invoke-DockMenuItem 'Exit ResDock'
    if (!$process.WaitForExit(3000)) { throw 'Exit failed' }
    'PASS dock exited'
} finally {
    if (!$process.HasExited) { $process.Kill() }
}
