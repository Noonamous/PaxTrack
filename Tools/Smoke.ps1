# Run with PowerShell 7.4+ for Windows in STA mode on a fresh verification extraction only.
[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$PackageRoot,[switch]$FileWorkflow,[switch]$WindowCapture)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Environment.ps1')
$pkg=(Resolve-Path -LiteralPath $PackageRoot).ProviderPath
$allowed=(Join-Path $root 'Build\Package check ')
if (!$pkg.StartsWith($allowed,[StringComparison]::OrdinalIgnoreCase) -or (Split-Path -Leaf $pkg) -ne 'PaxTrack') {
    throw 'Use the fresh isolated extraction made with Tools\Package.ps1.'
}
$launcher=Join-Path $pkg 'Launch PaxTrack.cmd'
$exe=Join-Path $pkg 'Release\PaxTrack.exe'
$data=Join-Path $pkg 'Data'
if (Test-Path -LiteralPath $data) {throw 'Use a fresh test extraction. This copy has existing data.'}
$log=Join-Path $root 'Evidence\Portable\Operator.txt'
[void][IO.Directory]::CreateDirectory((Split-Path -Parent $log))
"PaxTrack no-argument launch   $([DateTime]::UtcNow.ToString('O'))" | Set-Content -LiteralPath $log -Encoding UTF8
$launcher | Add-Content -LiteralPath $log -Encoding UTF8
function Record-OperatorCheck([string]$text) {
    $text | Add-Content -LiteralPath $log -Encoding UTF8
    Write-Host $text
}
function Confirm-OperatorCheck([bool]$condition,[string]$text){
    if(!$condition){throw $text}
    Record-OperatorCheck "PASS   $text"
}
function Find-OwnPlayer {
    Get-Process -Name PaxTrack -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | Select-Object -First 1
}
function Wait-PlayerButton([string]$name,[int]$ms=10000) {
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $condition=[System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Button),
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,$name))
    do {
        if($player.HasExited){throw "Player closed while looking for $name"}
        $player.Refresh()
        $handle=$player.MainWindowHandle
        if($handle -eq [IntPtr]::Zero){Start-Sleep -Milliseconds 75;continue}
        # A top-level HWND can predate WPF's accessibility provider on cold launches.
        $view=[System.Windows.Automation.AutomationElement]::FromHandle($handle)
        if(!$view -or $view.Current.ProcessId -ne $player.Id -or $view.Current.Name -ne 'PaxTrack'){
            Start-Sleep -Milliseconds 75;continue
        }
        $buttons=$view.FindAll([System.Windows.Automation.TreeScope]::Descendants,$condition)
        # An in-app dialog comes after the underlying view in the WPF tree.
        for($index=$buttons.Count-1;$index -ge 0;$index--){
            $button=$buttons[$index]
            if($null -ne $button -and $button.Current.IsEnabled -and !$button.Current.IsOffscreen){ return $button }
        }
        Start-Sleep -Milliseconds 60
    } while($timer.ElapsedMilliseconds -lt $ms)
    $types=$view.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Button))
    Record-OperatorCheck "Controls on timeout   $($view.Current.ClassName)   $($types.Count) buttons   responding $($player.Responding)"
    throw "Button unavailable in test window - $name"
}
function Invoke-PlayerButton([string]$name) {
    $button=Wait-PlayerButton $name
    $operation=$button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    $operation.Invoke()
    Record-OperatorCheck "PASS   Invoked $name"
}
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
if($WindowCapture){. (Join-Path $root 'Tests\Operator\Capture.ps1')}
if($null -ne (Find-OwnPlayer)){throw 'The test copy is already running.'}
Record-OperatorCheck "Runtime DLL SHA256   $((Get-FileHash -LiteralPath (Join-Path $pkg 'Release\PaxTrack.dll')).Hash)"
$runs=if($FileWorkflow){3}else{2}
for($iteration=1;$iteration -le $runs;$iteration++) {
    $player=$null
    try {
        $timer=[Diagnostics.Stopwatch]::StartNew()
        $shell=Start-Process -FilePath $env:ComSpec -ArgumentList ('/d /c ""{0}""' -f $launcher) -WorkingDirectory $pkg -WindowStyle Hidden -PassThru
        if (!$shell.WaitForExit(15000) -or $shell.ExitCode -ne 0) {throw 'Unmodified launcher failed.'}
        do {
            $player=Find-OwnPlayer
            if ($null -ne $player -and $player.MainWindowHandle -ne [IntPtr]::Zero){ break }
            Start-Sleep -Milliseconds 80
        } while ($timer.ElapsedMilliseconds -lt 30000)
        Confirm-OperatorCheck ($null -ne $player -and $player.MainWindowHandle -ne [IntPtr]::Zero -and $player.Path -eq $exe) "Launch $iteration owns the extracted executable and window"
        # Keep the process handle open so ExitCode survives a fast native window close.
        $held=$player.SafeHandle
        [void]$player.WaitForInputIdle(5000)
        $window=[System.Windows.Automation.AutomationElement]::FromHandle($player.MainWindowHandle)
        Confirm-OperatorCheck ($window.Current.ProcessId -eq $player.Id -and $window.Current.Name -eq 'PaxTrack') 'Correct application title and process'
        $null=Wait-PlayerButton 'Silent rehearsal' 30000
        $null=Wait-PlayerButton 'Play' 30000
        $window=[System.Windows.Automation.AutomationElement]::FromHandle($player.MainWindowHandle)
        $player.Refresh()
        $runtime=@($player.Modules | Where-Object {$_.ModuleName -in 'hostfxr.dll','hostpolicy.dll','coreclr.dll','PresentationFramework.dll'})
        Confirm-OperatorCheck ($runtime.Count -eq 4 -and @($runtime | Where-Object { (Split-Path -Parent $_.FileName) -ne (Join-Path $pkg 'Release') }).Count -eq 0) 'Bundled host, runtime and WPF loaded from this extraction'
        Record-OperatorCheck "PASS   Ready in silent rehearsal and stopped at $($timer.ElapsedMilliseconds) ms"
        Confirm-OperatorCheck (!(Test-Path -LiteralPath (Join-Path $data 'Stage\status-v1.json'))) 'No cue feed'
        $locked=$false
        $lockPath=Join-Path $data 'desk.lock'
        try {
            $other=[IO.File]::Open($lockPath,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::None)
            $other.Dispose()
        } catch [IO.IOException] {
            $locked=($_.Exception.HResult -band 0xFFFF) -eq 32
        }
        Confirm-OperatorCheck $locked 'The active desk holds an exclusive per-copy library lock'
        if ($iteration -eq 1) {
            if($WindowCapture){
                [void]$player.WaitForInputIdle(1500)
                Start-Sleep -Milliseconds 500
                Export-OperatorCapture 'NormalWindow'
            }
            Invoke-PlayerButton 'Mixer'
            $null=Wait-PlayerButton 'Reference routing'
            Invoke-PlayerButton 'Mute Reference'
            Invoke-PlayerButton 'Tracks'
            $null=Wait-PlayerButton 'Silent rehearsal'
            Invoke-PlayerButton 'Play'
            $null=Wait-PlayerButton 'Pause'
            $null=Wait-PlayerButton 'Silent rehearsal'
            if($WindowCapture){
                Start-Sleep -Milliseconds 2100
                $null=Wait-PlayerButton 'Pause'
                Export-OperatorCapture 'PlayingWindow'
            }
            Invoke-PlayerButton 'Pause'
            $null=Wait-PlayerButton 'Play'
            Invoke-PlayerButton 'Stop and cue   Home'
            Invoke-PlayerButton 'Help'
            Invoke-PlayerButton 'Tracks'
        }
        if ($iteration -eq 3) {
            . (Join-Path $root 'Tests\Operator\Workflow.ps1')
            Test-OperatorFiles
            if($WindowCapture){
                [void]$player.WaitForInputIdle(1500)
                Start-Sleep -Milliseconds 450
                Export-OperatorCapture 'ImportedSet'
            }
        }
        Invoke-PlayerButton 'Close PaxTrack'
        $closed=$player.WaitForExit(15000)
        Confirm-OperatorCheck ($closed -and $player.ExitCode -eq 0) "Clean process exit (closed $closed, exit $($player.ExitCode))"
        Confirm-OperatorCheck (!(Test-Path -LiteralPath (Join-Path $data 'session.active'))) 'Session marker cleared'
        $testAccess=[IO.File]::Open($lockPath,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::None)
        $testAccess.Dispose()
        Record-OperatorCheck 'PASS   The desk released the lock after close'
        $fixtures=Get-ChildItem -LiteralPath (Join-Path $data 'Sets') -Recurse -File -Filter set.json |
            ForEach-Object {Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8 | ConvertFrom-Json}
        $saved=$fixtures | Where-Object {$_.set.Name -eq 'Sunday rehearsal'} | Select-Object -First 1
        Confirm-OperatorCheck ($saved.format -eq 'paxtrack.set/1' -and $saved.set.Songs.Count -eq 4 -and $saved.set.Songs[0].Stems.Count -eq 6 -and $saved.set.Songs[0].Stems[0].Mute) 'Four practice items, six stems and saved reference mute in this copy'
    } finally {
        if ($null -ne $player -and !$player.HasExited -and $player.Path -eq $exe) {
            for ($try=0;$try -lt 3 -and !$player.HasExited;$try++){
                $player.Refresh()
                if($player.Path -ne $exe){break}
                [void]$player.CloseMainWindow()
                [void]$player.WaitForExit(1200)
            }
        }
    }
}
Record-OperatorCheck 'VERIFIED   No switch to Outputs, no physical arm, no hardware stream and no cue publication.'
