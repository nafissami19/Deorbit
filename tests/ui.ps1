# Clicks through the finished app and checks the files afterwards. Everything happens in a throwaway folder,
# apart from a few dummy files that pass through the Recycle Bin and one dummy app entry; both are removed again.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.IO.Compression.FileSystem
$box = Join-Path ([IO.Path]::GetTempPath()) ('deorbit-ui-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
$user = "$box\home"; $temp = "$user\AppData\Local\Temp"; $old = (Get-Date).AddDays(-20)
$appKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\DeorbitSelfTest'
function Put($p, $n) {
    New-Item -ItemType Directory -Force (Split-Path $p) | Out-Null
    $b = New-Object byte[] $n; (New-Object Random $n).NextBytes($b); [IO.File]::WriteAllBytes($p, $b)
    foreach ($i in (Get-Item $p), (Get-Item (Split-Path $p))) { $i.CreationTime = $old; $i.LastWriteTime = $old }
}
Put "$temp\junk\a.bin" 3000000
Put "$temp\keepme\b.bin" 2000000
[IO.File]::WriteAllBytes("$temp\fresh.bin", (New-Object byte[] 1000))
Put "$user\Documents\essay.docx" 5000
Put "$user\Downloads\pack\data.bin" 2500000
[IO.Compression.ZipFile]::CreateFromDirectory("$user\Downloads\pack", "$user\Downloads\pack.zip")
Put "$user\Downloads\OldSetup.exe" 1200000
Put "$user\Documents\report.pdf" 1500000
Copy-Item "$user\Documents\report.pdf" "$user\Documents\report (1).pdf"
Put "$user\code\web\package.json" 20
Put "$user\code\web\node_modules\x\index.js" 2200000
Put "$user\code\web\app.js" 300
Put "$user\AppData\Local\Deorbit Self Test\cache.bin" 4000
Set-Content "$box\un.cmd" '@reg delete HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\DeorbitSelfTest /f >nul'
New-Item $appKey -Force | Out-Null
Set-ItemProperty $appKey DisplayName 'Deorbit Self Test'
Set-ItemProperty $appKey UninstallString "`"$box\un.cmd`""

$script:fail = 0
function Check($ok, $what) { if ($ok) { "  ok    $what" } else { $script:fail++; "  FAIL  $what" } }
$A = [System.Windows.Automation.AutomationElement]; $S = [System.Windows.Automation.TreeScope]::Descendants
function Find($name, $kind = 'Button|CheckBox|Edit') {
    $c = New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $name)
    for ($i = 0; $i -lt 120; $i++) {
        $e = $win.FindAll($S, $c) | Where-Object { $_.Current.IsEnabled -and -not $_.Current.IsOffscreen -and $_.Current.ControlType.ProgrammaticName -match $kind } | Select-Object -First 1
        if ($e) { return $e }; Start-Sleep -Milliseconds 100
    }
    throw "not found on screen: $name"
}
function Click($name, $nth = 0) {
    $e = Find $name; $p = $null
    if ($nth) { $e = $win.FindAll($S, (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $name)))[$nth] }
    foreach ($t in [System.Windows.Automation.SelectionItemPattern], [System.Windows.Automation.TogglePattern], [System.Windows.Automation.InvokePattern]) {
        if ($e.TryGetCurrentPattern($t::Pattern, [ref]$p)) { if ($p.Select) { $p.Select() } elseif ($p.Toggle) { $p.Toggle() } else { $p.Invoke() }; break }
    }
    Start-Sleep -Milliseconds 250
}
$bin = "$($env:SystemDrive)\`$Recycle.Bin\" + [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
function InBin($part) { Get-ChildItem $bin -Force -Filter '$I*' | Where-Object { [Text.Encoding]::Unicode.GetString([IO.File]::ReadAllBytes($_.FullName)).Contains($part) } }

$p = Start-Process "$PSScriptRoot\..\Deorbit.exe" -ArgumentList '--sandbox', $box -PassThru
try {
    $c = New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $p.Id)
    for ($i = 0; $i -lt 80 -and -not $win; $i++) { Start-Sleep -Milliseconds 150; $win = $A::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $c) }

    'Clean'
    Click 'Scan'; Click 'Review'
    Check ($null -ne (Find 'Clean 5 MB')) 'finds the old temp files and not the fresh one'
    Click 'Clean 5 MB'; Click 'Cancel'
    Check ((Test-Path "$temp\junk\a.bin") -and (Test-Path "$temp\keepme\b.bin")) 'Cancel removes nothing'
    Click 'Show what is in here'; Click 'Never clean this' 1; Click 'Protect'
    Click 'Clean 3 MB'; Click 'Delete'; Click 'Done'
    Check (-not (Test-Path "$temp\junk")) 'Delete removes the junk'
    Check (Test-Path "$temp\keepme\b.bin") 'a protected folder survives'
    Check ((Test-Path "$temp\fresh.bin") -and (Test-Path "$user\Documents\essay.docx")) 'fresh and personal files survive'

    'Downloads'
    Click 'Downloads'; Click 'Select suggested'; Click 'Recycle 2 MB'; Click 'Move to Recycle Bin'; Click 'Done'
    Check (-not (Test-Path "$user\Downloads\pack.zip") -and (Test-Path "$user\Downloads\pack\data.bin")) 'the archive goes, the unpacked files stay'
    Check (@(InBin "$box\home\Downloads\pack.zip").Count -eq 1) 'the archive can be restored from the Recycle Bin'
    $null = Find 'Scan again'; Click 'Duplicates'; Click 'Select suggested'; Click 'Recycle 1 MB'; Click 'Move to Recycle Bin'; Click 'Done'
    Check (-not (Test-Path "$user\Documents\report (1).pdf") -and (Test-Path "$user\Documents\report.pdf")) 'the copy goes, the original stays'

    Click 'Old installers'; Click 'Select all'; Click 'Recycle 1 MB'; Click 'Move to Recycle Bin'; Click 'Done'
    Check (-not (Test-Path "$user\Downloads\OldSetup.exe")) 'Select all recycles old installers'

    'Projects'
    Click 'Projects'; Click ('web  ' + [char]0x203A + '  node_modules'); Click 'Delete 2 MB'; Click 'Delete'; Click 'Done'
    Check (-not (Test-Path "$user\code\web\node_modules") -and (Test-Path "$user\code\web\app.js")) 'node_modules goes, the code stays'

    'Disk space'
    Click 'Disk space'; Click 'My files'
    Check ($null -ne (Find 'Scan another drive')) 'the map opens'

    'Apps'
    Click 'Apps'
    (Find 'Search apps').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('Deorbit Self')
    Click 'Uninstall Deorbit Self Test'; Click 'Uninstall'; Click 'Move to Recycle Bin'; Click 'Done'
    Check (-not (Test-Path $appKey)) 'the uninstaller ran'
    Check (-not (Test-Path "$user\AppData\Local\Deorbit Self Test")) 'its leftover folder was found and removed'

    'Tune-up'
    Click 'Tune-up'; Click "Run: Fix websites that won't load"
    Check ($null -ne (Find 'Done' 'Text')) 'the DNS cache is emptied without administrator rights'

    for ($i = 0; $i -lt 50 -and (Test-Path "$user\AppData\Local\Deorbit\pending.txt"); $i++) { Start-Sleep -Milliseconds 100 }
    Check (-not (Get-ChildItem $box -Recurse -Force -Filter '*.deorbit-deleting')) 'the background sweep left nothing behind'

    'History'
    Click 'History'
    $log = Get-Content "$user\AppData\Local\Deorbit\history.tsv" -Raw
    Check ($log -match 'junk' -and $log -match 'pack\.zip' -and $log -match 'node_modules' -and $log -match 'Self Test' -and $log -notmatch 'app error') 'everything is in the history, without errors'
}
catch { $script:fail++; "  STOPPED  $_" }
finally {
    if (-not $p.HasExited) { $p.CloseMainWindow() | Out-Null; if (-not $p.WaitForExit(3000)) { $p.Kill() } }
    Remove-Item $appKey -ErrorAction SilentlyContinue
    foreach ($i in @(InBin "$box\")) {
        $data = Join-Path $bin ('$R' + $i.Name.Substring(2)); if (Test-Path -LiteralPath $data) { Remove-Item -LiteralPath $data -Recurse -Force }; Remove-Item -LiteralPath $i.FullName -Force
    }
    Remove-Item -LiteralPath $box -Recurse -Force -ErrorAction SilentlyContinue
}
if ($script:fail) { "$($script:fail) checks failed"; exit 1 }
'all interface checks passed'
