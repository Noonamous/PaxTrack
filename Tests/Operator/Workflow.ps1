# Helpers for Tools\Smoke.ps1 -FileWorkflow. Target only that process in a clean extraction.
function Set-FormText([string]$field,[string]$value){
    $filter=[System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Edit),
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,$field))
    $timer=[Diagnostics.Stopwatch]::StartNew()
    do {
        $editor=$window.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$filter)
        if($null -ne $editor -and $editor.Current.IsEnabled){break}
        Start-Sleep -Milliseconds 65
    } while($timer.ElapsedMilliseconds -lt 6000)
    if(!$editor -or $editor.Current.ProcessId -ne $player.Id){throw "Form input unavailable - $field"}
    $pattern=$editor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $pattern.SetValue($value)
    if($pattern.Current.Value -ne $value){throw "Could not enter $field"}
}
function Find-OwnFileDialog {
    $filter=[System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$player.Id),
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ClassNameProperty,'#32770'))
    $found=[System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children,$filter)
    if(!$found){$found=$window.FindFirst([System.Windows.Automation.TreeScope]::Children,$filter)}
    return $found
}
function Find-DialogId($parent,[string]$identifier) {
    $filter=[System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty,$identifier)
    return $parent.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$filter)
}
function Invoke-DialogAction($target,[string]$id) {
    if($id -notin '1','2'){throw 'Invalid dialog action'}
    $filter=[System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ClassNameProperty,'Button'),
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$id))
    $button=$target.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$filter)
    if(!$button -or $button.Current.ProcessId -ne $player.Id -or $player.Path -ne $exe) {throw 'Test file dialog ownership changed.'}
    [PaxTrackDialogCheck]::Click($target.Current.NativeWindowHandle,$button.Current.NativeWindowHandle,$player.Id)
}
function Submit-FileDialog([string]$title,[string[]]$items) {
    foreach ($item in $items) {
        if (![IO.Path]::GetFullPath($item).StartsWith($data+'\',[StringComparison]::OrdinalIgnoreCase)) {throw 'Unexpected input path.'}
    }
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $dialog=$null
    try {
        do {
            $dialog=Find-OwnFileDialog
            if($dialog -and $dialog.Current.Name -eq $title){break}
            Start-Sleep -Milliseconds 75
        } while ($timer.ElapsedMilliseconds -lt 9000)
        if(!$dialog -or $dialog.Current.Name -ne $title -or $dialog.Current.ProcessId -ne $player.Id){throw "Expected file dialog was unavailable - $title"}
        $timer.Restart()
        do {
            $nameControl=Find-DialogId $dialog 'FileNameControlHost'
            if(!$nameControl){$nameControl=Find-DialogId $dialog '1148'}
            if($nameControl){break}
            Start-Sleep -Milliseconds 75
        } while ($timer.ElapsedMilliseconds -lt 3000)
        if(!$nameControl){throw 'File name control unavailable.'}
        $timer.Restart()
        do {
            $editorFilter=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ClassNameProperty,'Edit')
            $control=$nameControl.FindFirst([System.Windows.Automation.TreeScope]::Subtree,$editorFilter)
            if($control -and $control.Current.ProcessId -eq $player.Id){break}
            Start-Sleep -Milliseconds 100
        } while($timer.ElapsedMilliseconds -lt 3000)
        if(!$control -or $control.Current.ProcessId -ne $player.Id){throw 'File name editor unavailable.'}
        $value=if($items.Count -eq 1){$items[0]}else{'"'+($items -join '" "')+'"'}
        [PaxTrackDialogCheck]::SetFiles($dialog.Current.NativeWindowHandle,$control.Current.NativeWindowHandle,$player.Id,$value)
        Invoke-DialogAction $dialog '1'
        $timer.Restart()
        do {
            Start-Sleep -Milliseconds 80
            $existing=Find-OwnFileDialog
            if(!$existing){break}
        } while($timer.ElapsedMilliseconds -lt 6500)
        if($existing){throw "File dialog remained open - $title"}
        Record-OperatorCheck "PASS   Submitted native dialog - $title"
    } finally {
        $remaining=Find-OwnFileDialog
        if($remaining -and $remaining.Current.Name -eq $title -and $remaining.Current.ProcessId -eq $player.Id) {
            Invoke-DialogAction $remaining '2'
            Start-Sleep -Milliseconds 450
        }
    }
}
function Test-OperatorFiles {
    if($player.Path -ne $exe -or $window.Current.ProcessId -ne $player.Id -or !$FileWorkflow -or $iteration -ne 3){throw 'This test requires a private operator launch.'}
    if(!('PaxTrackDialogCheck' -as [type])){Add-Type -LiteralPath (Join-Path $PSScriptRoot 'Dialog.cs')}
    $sets=Join-Path $data 'Sets'
    $docs=@(Get-ChildItem -LiteralPath $sets -Recurse -File -Filter set.json)
    if($docs.Count -ne 1){throw 'Only the original generated signal set may be used.'}
    $check=(Get-Content -LiteralPath $docs[0].FullName -Raw -Encoding UTF8|ConvertFrom-Json).set
    if($check.Name -ne 'Sunday rehearsal' -or $check.Songs[0].Title -ne 'Channel check'){throw 'Missing generated fixture.'}
    $files=@()
    $laneIds=@(0,1,4)
    $inputNames=@('Room.wav','Drums.wav','Guide.wav')
    for($i=0;$i -lt 3;$i++) {
        $name=$check.Songs[0].Stems[$laneIds[$i]].File
        if($name -notmatch '^Audio/[a-f0-9]{64}\.wav$'){throw 'Unexpected source type.'}
        $destination=Join-Path $data $inputNames[$i]
        [IO.File]::Copy((Join-Path $docs[0].DirectoryName $name),$destination)
        $files+=$destination
    }
    $backup=Join-Path $data 'Operator check.paxtrack'
    Invoke-PlayerButton 'Sets'
    Invoke-PlayerButton 'New set'
    Set-FormText 'Set name' 'Operator rehearsal'
    Invoke-PlayerButton 'Create set'
    Invoke-PlayerButton 'Add song'
    Set-FormText 'Song title' 'Alignment'
    Set-FormText 'Source bpm' '104'
    Invoke-PlayerButton 'Add song'
    Invoke-PlayerButton 'Import stems'
    Submit-FileDialog 'Choose aligned stems you have permission to use' $files
    $null=Wait-PlayerButton 'Cancel'
    Invoke-PlayerButton 'Import stems'
    $null=Wait-PlayerButton 'Mute Room' 20000
    $null=Wait-PlayerButton 'Mute Guide'
    $null=Wait-PlayerButton 'Mute Drums'
    Record-OperatorCheck 'PASS   All three imported stems have active controls'
    Invoke-PlayerButton 'Arrange'
    Invoke-PlayerButton 'Add marker'
    Set-FormText 'Section name' 'Handoff'
    Set-FormText 'Start time in minutes and seconds' '00:08.25'
    Set-FormText 'Guide cue' 'Check the signal.'
    Invoke-PlayerButton 'Add marker'
    Invoke-PlayerButton 'Set passes for Handoff'
    Set-FormText 'Total passes' '2'
    Invoke-PlayerButton 'Set passes'
    Invoke-PlayerButton 'Sets'
    Invoke-PlayerButton 'Export backup'
    Submit-FileDialog 'Export a portable set' @($backup)
    $clock=[Diagnostics.Stopwatch]::StartNew()
    while(!(Test-Path -LiteralPath $backup) -and $clock.ElapsedMilliseconds -lt 30000){Start-Sleep -Milliseconds 100}
    Confirm-OperatorCheck ((Test-Path -LiteralPath $backup) -and (Get-Item -LiteralPath $backup).Length -gt 10000) 'Full audio backup created in isolated data folder'
    Invoke-PlayerButton 'Import backup'
    Submit-FileDialog 'Import a portable set' @($backup)
    $null=Wait-PlayerButton 'Mute Room' 30000
    $null=Wait-PlayerButton 'Silent rehearsal'
    $null=Wait-PlayerButton 'Play'
    $copies=@(Get-ChildItem -LiteralPath $sets -Recurse -File -Filter set.json |
        ForEach-Object {(Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8|ConvertFrom-Json).set} |
        Where-Object {$_.Name -eq 'Operator rehearsal'})
    Confirm-OperatorCheck ($copies.Count -eq 2 -and $copies[0].Id -ne $copies[1].Id) 'Import created a distinct set and retained the original'
    foreach($copy in $copies){
        $item=$copy.Songs[0]
        $guide=$item.Stems | Where-Object {$_.Name -eq 'Guide'}
        Confirm-OperatorCheck ($item.Bpm -eq 104 -and $item.Sections[1].Start -eq 396000 -and $item.Sections[1].Cue -eq 'Check the signal.' -and $item.Arrangement[1].Repeats -eq 2 -and $guide.Role -eq 'Guide' -and $guide.Output -eq 0) 'Tempo, 8.25 s marker, cue, repeats and disabled guide route survived'
    }
}
