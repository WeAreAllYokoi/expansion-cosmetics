#Requires -Version 7.0
[CmdletBinding()]
param(
    [string]$Server = '',
    [string]$Bot = '',
    [string]$Viewer = '',
    [string]$FrameCompare = '',
    [string]$Rom = '',
    [string]$GameAssembly = '',
    [string]$GameId = 'emerald-expansion-1.18.0-d3a8882-admg101-r46',
    [string]$BaseSave = '',
    [string]$ServerMods = '',
    [string]$ClientMods = '',
    [string]$Out = '',
    [string]$Scene = '',
    [switch]$SkipPc,
    [string]$Timeline = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Ensure directories exist without failing if already present.
function Ensure-Directory {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) {
        New-Item -ItemType Directory -Path $Path -Force | Out-Null
    }
}

# Build the test version of the mod and stage all server mod zips.
function Build-ModAndStageMods {
    param(
        [string]$RepoRoot,
        [string]$OutDir,
        [string]$ServerModsDir
    )

    $modBuildDir = Join-Path $OutDir 'mod'
    $modsDir = Join-Path $OutDir 'mods'
    Ensure-Directory -Path $modBuildDir
    Ensure-Directory -Path $modsDir

    Write-Host 'Building character-items test build...'
    & dotnet build $RepoRoot -c Release -p:CharacterItemsTest=true -o $modBuildDir | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build failed with exit code $LASTEXITCODE."
    }

    # The build doesn't copy the manifest; the package takes it from the repository
    Copy-Item -LiteralPath (Join-Path $RepoRoot 'mod.json') -Destination $modBuildDir -Force
    $modJson = Join-Path $modBuildDir 'mod.json'
    $modDll = Join-Path $modBuildDir 'character-items.dll'
    if (-not (Test-Path -LiteralPath $modJson) -or -not (Test-Path -LiteralPath $modDll)) {
        throw "Expected mod.json and character-items.dll in $modBuildDir."
    }

    $modZip = Join-Path $modsDir 'character-items.zip'
    Compress-Archive -Path $modJson, $modDll -DestinationPath $modZip -Force

    # The servers' own mods: server-mods.txt lists them by id when it's there (the folder also holds players' themes)
    $listFile = Join-Path $ServerModsDir 'server-mods.txt'
    $listed = if (Test-Path -LiteralPath $listFile) { @(Get-Content -LiteralPath $listFile | ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith('#') }) } else { $null }
    $otherZips = Get-ChildItem -LiteralPath $ServerModsDir -Filter '*.zip' -File |
        Where-Object { $_.Name -ne 'character-items.zip' -and ($null -eq $listed -or $listed -contains $_.BaseName) }
    foreach ($zip in $otherZips) {
        Copy-Item -LiteralPath $zip.FullName -Destination (Join-Path $modsDir $zip.Name) -Force
    }

    return $modsDir
}

# The newest result.json a scenario run wrote under a user-data folder, or $null when there is none.
function Find-ScenarioResult {
    param([string]$UserDataDir)

    $scenariosRoot = Join-Path $UserDataDir 'scenarios'
    if (-not (Test-Path -LiteralPath $scenariosRoot)) {
        return $null
    }

    return Get-ChildItem -LiteralPath $scenariosRoot -Filter 'result.json' -Recurse -File |
        Sort-Object LastWriteTimeUtc -Descending |
        Select-Object -First 1
}

# Why a result.json does not say Passed, or $null when it does.
function Get-ScenarioFailure {
    param($Result)

    $passed = $false
    if ($Result.PSObject.Properties['passed']) {
        $passed = [bool]$Result.passed
    }
    elseif ($Result.PSObject.Properties['status']) {
        $passed = ([string]$Result.status) -ieq 'Passed'
    }
    elseif ($Result.PSObject.Properties['result']) {
        $passed = ([string]$Result.result) -ieq 'Passed'
    }
    elseif ($Result.PSObject.Properties['outcome']) {
        $passed = ([string]$Result.outcome) -ieq 'Passed'
    }

    if ($passed) {
        return $null
    }

    foreach ($prop in @('summary', 'message', 'error', 'reason', 'details')) {
        if ($Result.PSObject.Properties[$prop] -and -not [string]::IsNullOrWhiteSpace([string]$Result.$prop)) {
            return [string]$Result.$prop
        }
    }

    return ($Result | ConvertTo-Json -Compress)
}

# Check scenario result.json to confirm the scenario passed.
function Assert-ScenarioPassed {
    param(
        [string]$UserDataDir,
        [string]$ScenarioName
    )

    $resultFile = Find-ScenarioResult -UserDataDir $UserDataDir
    if ($null -eq $resultFile) {
        throw "Scenario '$ScenarioName' did not produce result.json under $UserDataDir."
    }

    $result = Get-Content -LiteralPath $resultFile.FullName -Raw | ConvertFrom-Json
    $failure = Get-ScenarioFailure -Result $result
    if ($null -ne $failure) {
        throw "Scenario '$ScenarioName' failed: $failure"
    }
}

# Generate start saves from every JSON scenario under tests\server\saves.
function Build-StartSaves {
    param(
        [string]$SavesJsonDir,
        [string]$OutDir,
        [string]$ModsDir
    )

    $savesOutDir = Join-Path $OutDir 'saves'
    Ensure-Directory -Path $savesOutDir

    $modZip = Join-Path $ModsDir 'character-items.zip'
    $jsonFiles = Get-ChildItem -LiteralPath $SavesJsonDir -Filter '*.json' -File | Sort-Object Name

    foreach ($jsonFile in $jsonFiles) {
        $saveName = [System.IO.Path]::GetFileNameWithoutExtension($jsonFile.Name)
        Write-Host "Generating start save '$saveName'..."

        $workDir = Join-Path $OutDir "save-work\$saveName"
        $udDir = Join-Path $workDir 'ud'
        $outSubDir = Join-Path $workDir 'out'
        $udSaves = Join-Path $udDir 'saves'
        $udMods = Join-Path $udDir 'mods'

        Ensure-Directory -Path $udSaves
        Ensure-Directory -Path $udMods
        Ensure-Directory -Path $outSubDir

        $targetSave = Join-Path $udSaves 'emerald-expansion.admgsave'
        Copy-Item -LiteralPath $BaseSave -Destination $targetSave -Force
        Copy-Item -LiteralPath $modZip -Destination (Join-Path $udMods 'character-items.zip') -Force

        & $Viewer --scenario $jsonFile.FullName --game $GameId --rom $Rom --game-assembly $GameAssembly --out $outSubDir --user-data $udDir --until 4000 --every 1000 | Out-Host
        $viewerExit = $LASTEXITCODE

        Assert-ScenarioPassed -UserDataDir $udDir -ScenarioName $saveName
        if ($viewerExit -ne 0) {
            throw "Scenario '$saveName' viewer exited with code $viewerExit."
        }

        Copy-Item -LiteralPath $targetSave -Destination (Join-Path $savesOutDir "$saveName.admgsave") -Force
    }

    return $savesOutDir
}

# Parse a .scene file into metadata, pixel-check inputs, a script for each player, and shot frame numbers.
function ConvertFrom-SceneFile {
    param([string]$ScenePath)

    $saveName = ''

    $watcherName = $null
    $watcherOffset = $null
    $anchorTolerance = 2
    $watcherTolerance = 0
    $looks = ''
    $month = ''
    $settings = [System.Collections.Generic.List[string]]::new()
    $pixelLines = [System.Collections.Generic.List[string]]::new()
    $stepsA = [System.Collections.Generic.List[object]]::new()
    $stepsB = [System.Collections.Generic.List[object]]::new()
    $shots = [System.Collections.Generic.List[object]]::new()

    # Frames player B's script has used. B presses through the title like A, then only waits and screenshots:
    # its pictures run on past the scene so the runner can match them to A's shots by when the files were written.
    $bFrames = 0

    $pixelLines.Add('# Generated from ' + [System.IO.Path]::GetFileName($ScenePath))
    $cursor = 1

    $rawLines = Get-Content -LiteralPath $ScenePath
    foreach ($rawLine in $rawLines) {
        $line = ($rawLine -replace '#.*$', '').Trim()
        if ([string]::IsNullOrWhiteSpace($line)) {
            continue
        }

        $parts = $line -split '\s+', 2
        $cmd = $parts[0].ToLowerInvariant()
        $arg = if ($parts.Count -gt 1) { $parts[1].Trim() } else { '' }

        switch ($cmd) {
            'save' {
                $saveName = $arg
            }
            'watcher' {
                # player B's start save; without it B starts where A does
                $watcherName = $arg
            }
            'watcher-offset' {
                # where player B stands relative to A, in map tiles (B minus A)
                $tokens = $arg -split '\s+'
                $dx = 0
                $dy = 0
                if ($tokens.Count -ne 2 -or -not [int]::TryParse($tokens[0], [ref]$dx) -or -not [int]::TryParse($tokens[1], [ref]$dy)) {
                    throw "Scene $ScenePath has a 'watcher-offset' line without two whole numbers (DX DY)."
                }
                $watcherOffset = [PSCustomObject]@{
                    Dx = $dx
                    Dy = $dy
                }
            }
            'watcher-tolerance' {
                # the percent of player A's box that may differ between A's picture and B's, for the watcher check
                if (-not [double]::TryParse($arg, [System.Globalization.NumberStyles]::Float, [System.Globalization.CultureInfo]::InvariantCulture, [ref]$watcherTolerance)) {
                    throw "Scene $ScenePath has a 'watcher-tolerance' line without a number."
                }
            }
            'anchor-tolerance' {
                # the percent of player A's box that may differ from the server's picture when A waits for a shot
                if (-not [double]::TryParse($arg, [System.Globalization.NumberStyles]::Float, [System.Globalization.CultureInfo]::InvariantCulture, [ref]$anchorTolerance)) {
                    throw "Scene $ScenePath has an 'anchor-tolerance' line without a number."
                }
            }
            'looks' {
                $looks = $arg
            }
            'month' {
                $month = $arg
            }
            'set' {
                if (-not [string]::IsNullOrWhiteSpace($arg)) {
                    $settings.Add($arg)
                }
            }
            'title' {
                # Press A every 75 frames from frame 120 to 1170, then wait 300 frames.
                $titleStart = 120
                $titleEnd = 1170
                $step = 75
                $holdFrames = 4

                $pixelLines.Add("$($titleStart - 1) none")
                $stepsA.Add([ordered]@{ do = 'wait'; frames = $titleStart - 1 })
                $stepsB.Add([ordered]@{ do = 'wait'; frames = $titleStart - 1 })
                $bFrames += $titleStart - 1
                for ($f = $titleStart; $f -le $titleEnd; $f += $step) {
                    $pixelLines.Add("$holdFrames A")
                    $stepsA.Add([ordered]@{ do = 'press'; buttons = 'A'; frames = $holdFrames })
                    $stepsB.Add([ordered]@{ do = 'press'; buttons = 'A'; frames = $holdFrames })
                    $bFrames += $holdFrames
                    if ($f -lt $titleEnd) {
                        $gap = $step - $holdFrames
                        $pixelLines.Add("$gap none")
                        $stepsA.Add([ordered]@{ do = 'wait'; frames = $gap })
                        $stepsB.Add([ordered]@{ do = 'wait'; frames = $gap })
                        $bFrames += $gap
                    }
                }
                $pixelLines.Add('300 none')
                $stepsA.Add([ordered]@{ do = 'wait'; frames = 300 })
                $stepsB.Add([ordered]@{ do = 'wait'; frames = 300 })
                $bFrames += 300
                $cursor += ($titleEnd - 1) + $holdFrames + 300
            }
            'wait' {
                $frames = [int]$arg
                if ($frames -gt 0) {
                    $pixelLines.Add("$frames none")
                    $stepsA.Add([ordered]@{ do = 'wait'; frames = $frames })
                    $cursor += $frames
                }
            }
            'press' {
                $tokens = $arg -split '\s+'
                $buttons = $tokens[0].ToUpperInvariant()
                if ($tokens.Count -ge 2) {
                    $holdFrames = [int]$tokens[1]
                    $pixelLines.Add("$holdFrames $buttons")
                    $stepsA.Add([ordered]@{ do = 'press'; buttons = $buttons; frames = $holdFrames })
                    $cursor += $holdFrames
                }
                else {
                    $pixelLines.Add("4 $buttons")
                    $pixelLines.Add('4 none')
                    $stepsA.Add([ordered]@{ do = 'press'; buttons = $buttons; frames = 4 })
                    $stepsA.Add([ordered]@{ do = 'wait'; frames = 4 })
                    $cursor += 8
                }
            }
            'hold' {
                $tokens = $arg -split '\s+'
                $buttons = $tokens[0].ToUpperInvariant()
                $holdFrames = [int]$tokens[1]
                $pixelLines.Add("$holdFrames $buttons")
                $stepsA.Add([ordered]@{ do = 'press'; buttons = $buttons; frames = $holdFrames })
                $cursor += $holdFrames
            }
            'shot' {
                $name = $arg
                $image = Get-ShotImageName -Frame $cursor
                $shots.Add([PSCustomObject]@{
                    Name  = $name
                    Frame = $cursor
                    Image = $image
                })

                # Player A waits until their own PC shows what the server drew at this frame before taking the shot. A shot
                # taken mid-step (-walking, -riding) isn't waited on: one exact frame of a step rarely comes back, and the
                # standing shots before and after keep A in step with the server
                if ($name -notmatch '-(walking|riding)$') {
                    $stepsA.Add([ordered]@{
                        do        = 'waitPicture'
                        image     = $image
                        tolerance = $anchorTolerance
                        region    = @(96, 40, 48, 64)
                        frames    = 900
                        optional  = $true
                    })
                }
                $stepsA.Add([ordered]@{ do = 'screenshot'; name = $name })
            }
            default {
                throw "Unknown directive '$cmd' in scene file $ScenePath."
            }
        }
    }

    if ([string]::IsNullOrWhiteSpace($saveName)) {
        throw "Scene $ScenePath is missing a 'save' line."
    }

    $lastFrame = $cursor - 1
    foreach ($shot in $shots) {
        if ($shot.Frame -gt $lastFrame) {
            $lastFrame = $shot.Frame
        }
    }

    # Player B screenshots every 10 frames from the end of the title until 1500 frames past the scene's last frame: A waits
    # on its pictures, so it finishes later than the scene's frames say
    # A's shots can land later than their scene frame while A waits for the server's picture, so B's pictures run
    # on and the runner matches each of A's shots to B's picture whose file was written closest in time.
    $bPictureTarget = $lastFrame + 1500
    $bPictureNumber = 0
    while ($bFrames -lt $bPictureTarget) {
        $waitFrames = [Math]::Min(10, $bPictureTarget - $bFrames)
        $stepsB.Add([ordered]@{ do = 'wait'; frames = $waitFrames })
        $bFrames += $waitFrames
        $bPictureNumber++
        $stepsB.Add([ordered]@{ do = 'screenshot'; name = 'b-' + $bPictureNumber.ToString('D6') })
    }

    return [PSCustomObject]@{
        Name          = [System.IO.Path]::GetFileNameWithoutExtension($ScenePath)
        SaveName      = $saveName
        WatcherName   = if ($watcherName) { $watcherName } else { $saveName }
        WatcherOffset = $watcherOffset
        WatcherTolerance = $watcherTolerance
        Looks         = $looks
        Month         = $month
        Settings      = $settings.ToArray()
        PixelLines    = $pixelLines.ToArray()
        ScriptStepsA  = $stepsA.ToArray()
        ScriptStepsB  = $stepsB.ToArray()
        Shots         = $shots.ToArray()
        LastFrame     = $lastFrame
    }
}

# The name frame-compare gives the pixel check's own picture of a frame, the file a player A wait compares with.
function Get-ShotImageName {
    param([int]$Frame)

    return 'p1-' + $Frame.ToString('D6') + '-game.png'
}

# Write one player's scenario script: its name, a frame limit, and the steps.
function Write-SceneScript {
    param(
        [string]$Path,
        [string]$Name,
        [long]$TimeoutFrames,
        [object[]]$Steps
    )

    $script = [ordered]@{
        name          = $Name
        timeoutFrames = $TimeoutFrames
        steps         = @($Steps)
    }
    $json = $script | ConvertTo-Json -Depth 12
    [System.IO.File]::WriteAllText($Path, $json, [System.Text.UTF8Encoding]::new($false))
}

# Write a minimal header-and-end timeline file for the server.
function Write-MinimalTimeline {
    param(
        [string]$Path,
        [int]$EndFrame
    )

    $headerObj = [ordered]@{
        type           = 'header'
        format         = 'admg101-input-timeline'
        version        = 1
        build          = [ordered]@{
            gameId             = $GameId
            romSha1            = (Get-FileHash -LiteralPath $Rom -Algorithm SHA1).Hash.ToLowerInvariant()
            profileRevision    = ''
            gameAssembly       = ''
            gameAssemblySha256 = ''
            functionCount      = 0
            hostVersion        = ''
        }
        rtcStartUtc    = '2000-01-01T00:00:00Z'
        checkpointEvery = 60
        startSaves     = @()
        mods           = @()
    }
    $endObj = [ordered]@{
        type   = 'end'
        frame  = $EndFrame
        reason = 'generated'
    }

    $lines = @(
        ($headerObj | ConvertTo-Json -Compress -Depth 5),
        '{"type":"input","frame":0,"buttons":"None"}',
        ($endObj | ConvertTo-Json -Compress)
    )
    [System.IO.File]::WriteAllLines($Path, $lines, [System.Text.UTF8Encoding]::new($false))
}

# Build a ProcessStartInfo with scene-specific environment variables isolated to the child process.
function New-ServerProcessStartInfo {
    param(
        [string[]]$Arguments,
        [string]$Looks,
        [string]$Month,
        [bool]$RedirectOutput
    )

    $psi = [System.Diagnostics.ProcessStartInfo]::new($Server)
    foreach ($arg in $Arguments) {
        $psi.ArgumentList.Add($arg)
    }
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.Environment['CHARACTER_ITEMS_TEST'] = '5'
    $psi.Environment['CHARACTER_ITEMS_LOOKS'] = $Looks

    if (-not [string]::IsNullOrWhiteSpace($Month)) {
        $psi.Environment['CHARACTER_ITEMS_MONTH'] = $Month
    }
    else {
        $psi.Environment.Remove('CHARACTER_ITEMS_MONTH') | Out-Null
    }

    if ($RedirectOutput) {
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
    }

    return $psi
}

# Starts a process with its output and errors written to two log files (LogPath and LogPath.err). The scene's
# environment variables are set for the new process only: they're set here while it starts, then put back.
function Start-LoggedProcess {
    param(
        [System.Diagnostics.ProcessStartInfo]$StartInfo,
        [string]$LogPath
    )

    $names = @('CHARACTER_ITEMS_TEST', 'CHARACTER_ITEMS_LOOKS', 'CHARACTER_ITEMS_MONTH')
    $before = @{}
    foreach ($name in $names) {
        $before[$name] = [Environment]::GetEnvironmentVariable($name)
        $value = if ($StartInfo.Environment.ContainsKey($name)) { $StartInfo.Environment[$name] } else { $null }
        [Environment]::SetEnvironmentVariable($name, $value)
    }

    try {
        $quoted = @($StartInfo.ArgumentList | ForEach-Object { if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ } })
        $proc = Start-Process -FilePath $StartInfo.FileName -ArgumentList $quoted -WindowStyle Hidden -PassThru `
            -RedirectStandardOutput $LogPath -RedirectStandardError "$LogPath.err"
    }
    finally {
        foreach ($name in $names) {
            [Environment]::SetEnvironmentVariable($name, $before[$name])
        }
    }

    return [PSCustomObject]@{
        Process = $proc
        Writer  = $null
    }
}

# Find a free local TCP port.
function Get-FreeTcpPort {
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $port = ([System.Net.IPEndPoint]$listener.LocalEndpoint).Port
    $listener.Stop()
    return $port
}

# Copy scene settings files into the run's settings directory.
function Copy-SceneSettings {
    param(
        [string]$SourceSettingsDir,
        [string]$TargetSettingsDir,
        [string[]]$Settings = @()
    )

    Ensure-Directory -Path $TargetSettingsDir
    $iniFiles = Get-ChildItem -LiteralPath $SourceSettingsDir -Filter '*.ini' -File
    foreach ($ini in $iniFiles) {
        Copy-Item -LiteralPath $ini.FullName -Destination (Join-Path $TargetSettingsDir $ini.Name) -Force
    }

    # A scene's "set NAME = VALUE" is the mod's own setting: the server's --set only knows the server's, so the line is
    # written into the mod's settings file, replacing the one of that name
    $modIni = Join-Path $TargetSettingsDir 'character-items.ini'
    foreach ($setting in $Settings) {
        $name = ($setting -split '=', 2)[0].Trim()
        $lines = @(Get-Content -LiteralPath $modIni)
        $index = [Array]::FindIndex($lines, [Predicate[string]] { param($line) ($line -split '=', 2)[0].Trim() -eq $name -and -not $line.TrimStart().StartsWith(';') })
        if ($index -lt 0) {
            throw "character-items.ini has no setting called '$name'."
        }
        $lines[$index] = $setting.Trim()
        Set-Content -LiteralPath $modIni -Value $lines
    }
}

# A picture's path from the report's folder, with forward slashes for the HTML page; empty when there is no picture
function Get-ReportPath {
    param([AllowNull()][string]$Path)
    if ([string]::IsNullOrEmpty($Path)) { return '' }
    return [System.IO.Path]::GetRelativePath($Out, $Path).Replace('\', '/')
}

# Find a shot's PNG wherever the bot wrote it, by the name the screenshot step gave it.
function Find-ShotPng {
    param(
        [string]$SearchRoot,
        [string]$Name
    )

    if (-not (Test-Path -LiteralPath $SearchRoot)) {
        return $null
    }

    $match = Get-ChildItem -LiteralPath $SearchRoot -Filter '*.png' -Recurse -File |
        Where-Object { $_.BaseName -eq $Name } |
        Sort-Object LastWriteTimeUtc -Descending |
        Select-Object -First 1
    if ($null -ne $match) {
        return $match.FullName
    }

    return $null
}

# Player B's periodic picture whose file was written closest to a time, or $null when B wrote none.
function Find-ClosestBPicture {
    param(
        [string]$SearchRoot,
        [datetime]$When
    )

    if (-not (Test-Path -LiteralPath $SearchRoot)) {
        return $null
    }

    $closest = $null
    $closestGapMs = $null
    foreach ($picture in Get-ChildItem -LiteralPath $SearchRoot -Filter 'b-*.png' -Recurse -File) {
        $gapMs = [math]::Abs(($picture.LastWriteTimeUtc - $When).TotalMilliseconds)
        if ($null -eq $closestGapMs -or $gapMs -lt $closestGapMs) {
            $closest = $picture
            $closestGapMs = $gapMs
        }
    }

    if ($null -eq $closest) {
        return $null
    }

    return [PSCustomObject]@{
        File  = $closest
        GapMs = $closestGapMs
    }
}

# Player B's periodic pictures whose files were written within a time window, ordered closest first.
function Find-BPicturesNear {
    param(
        [string]$SearchRoot,
        [datetime]$When,
        [double]$WindowMs = 2500
    )

    if (-not (Test-Path -LiteralPath $SearchRoot)) {
        return @()
    }

    $matches = [System.Collections.Generic.List[object]]::new()
    foreach ($picture in Get-ChildItem -LiteralPath $SearchRoot -Filter 'b-*.png' -Recurse -File) {
        $gapMs = [math]::Abs(($picture.LastWriteTimeUtc - $When).TotalMilliseconds)
        if ($gapMs -le $WindowMs) {
            $matches.Add([PSCustomObject]@{
                File  = $picture
                GapMs = $gapMs
            })
        }
    }

    return @($matches | Sort-Object GapMs)
}

# Find the pixel check's PNG of a frame in a directory by matching its frame number in the filename.
function Find-FramePng {
    param(
        [string]$SearchRoot,
        [int]$Frame
    )

    if (-not (Test-Path -LiteralPath $SearchRoot)) {
        return $null
    }

    # frame-compare names them <player>-<frame>.png, the number padded with zeros
    $match = Get-ChildItem -LiteralPath $SearchRoot -Filter '*.png' -File |
        Where-Object { $_.BaseName -match '-(\d+)$' -and [int]$Matches[1] -eq $Frame } | Select-Object -First 1
    if ($null -ne $match) {
        return $match.FullName
    }

    return $null
}

# Parse frame-compare list.csv and return differing counts per frame plus any non-zero frames.
function Read-FrameCompareCsv {
    param([string]$CsvPath)

    $rows = Import-Csv -LiteralPath $CsvPath
    $diffByFrame = @{}
    $nonZeroFrames = [System.Collections.Generic.List[string]]::new()

    foreach ($row in $rows) {
        $props = @($row.PSObject.Properties)
        if ($props.Count -lt 2) {
            continue
        }

        $frameVal = $null
        $diffVal = $null

        foreach ($p in $props) {
            if ($p.Name -match 'frame') {
                $frameVal = [string]$p.Value
            }
            elseif ($p.Name -match 'diff|pixel|count|mismatch') {
                $diffVal = [int]$p.Value
            }
        }

        if ($null -eq $frameVal) {
            $frameVal = [string]$props[0].Value
        }
        if ($null -eq $diffVal) {
            $diffVal = [int]$props[$props.Count - 1].Value
        }

        $diffByFrame[$frameVal] = $diffVal
        if ($diffVal -ne 0) {
            $nonZeroFrames.Add("frame $frameVal ($diffVal differing pixels)")
        }
    }

    return [PSCustomObject]@{
        DiffByFrame   = $diffByFrame
        NonZeroFrames = $nonZeroFrames.ToArray()
    }
}

# Read a bitmap's pixels as BGRA bytes, row by row (each row padded to the bitmap's stride).
function Read-PicturePixels {
    param([System.Drawing.Bitmap]$Bitmap)

    $rect = [System.Drawing.Rectangle]::new(0, 0, $Bitmap.Width, $Bitmap.Height)
    $data = $Bitmap.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $stride = $data.Stride
    try {
        $bytes = [byte[]]::new($stride * $Bitmap.Height)
        [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $bytes, 0, $bytes.Length)
    }
    finally {
        $Bitmap.UnlockBits($data)
    }

    return [PSCustomObject]@{
        Bytes  = $bytes
        Stride = $stride
    }
}

# Compare A as A's own PC draws them with A as B's PC draws them. When OutPath is given, save both boxes side by
# side with the differing pixels in magenta. Returns the number of differing pixels.
function Compare-WatcherPicture {
    param(
        [string]$APath,
        [string]$BPath,
        [int]$Dx,
        [int]$Dy,
        [string]$OutPath = ''
    )

    Add-Type -AssemblyName System.Drawing

    $magenta = [byte[]](255, 0, 255, 255)   # BGRA
    $writeOut = -not [string]::IsNullOrWhiteSpace($OutPath)

    $aImage = $null
    $bImage = $null
    $outImage = $null
    try {
        $aImage = [System.Drawing.Bitmap]::new($APath)
        $bImage = [System.Drawing.Bitmap]::new($BPath)

        # The game screen is 240x160 enlarged by the PC's own factor (the bots write 2x, the viewer wrote 3x). The box
        # is the player's own 32-pixel-wide sprite area (x 104-135, y 50-89 in game pixels), in the middle of their own screen:
        # it leaves out the tile beside them, whose animated flowers or water each game animates on its own clock. A map tile
        # is 16 game pixels, so B's screen shows A that much in the other direction from B's own middle.
        if ($aImage.Width % 240 -ne 0 -or $aImage.Height % 160 -ne 0 -or ($aImage.Width / 240) -ne ($aImage.Height / 160)) {
            throw "Player A's picture $APath is $($aImage.Width)x$($aImage.Height), not a whole multiple of 240x160."
        }
        if ($bImage.Width -ne $aImage.Width -or $bImage.Height -ne $aImage.Height) {
            throw "Player B's picture $BPath is $($bImage.Width)x$($bImage.Height); player A's is $($aImage.Width)x$($aImage.Height)."
        }
        $scale = [int]($aImage.Width / 240)
        $boxWidth = 32 * $scale
        $boxHeight = 40 * $scale
        # How many pixels the box holds, for a scene's watcher-tolerance
        $script:WatcherBoxPixels = $boxWidth * $boxHeight
        $aLeft = 104 * $scale
        $aTop = 50 * $scale
        $bLeft = $aLeft - ($Dx * 16 * $scale)
        $bTop = $aTop - ($Dy * 16 * $scale)

        if ($aLeft -lt 0 -or $aTop -lt 0 -or $aLeft + $boxWidth -gt $aImage.Width -or $aTop + $boxHeight -gt $aImage.Height) {
            throw "Player A's picture $APath is too small for the ${boxWidth}x${boxHeight} box at ($aLeft,$aTop)."
        }
        if ($bLeft -lt 0 -or $bTop -lt 0 -or $bLeft + $boxWidth -gt $bImage.Width -or $bTop + $boxHeight -gt $bImage.Height) {
            throw "Player B's picture $BPath is too small for the ${boxWidth}x${boxHeight} box at ($bLeft,$bTop)."
        }

        $aPixels = Read-PicturePixels -Bitmap $aImage
        $bPixels = Read-PicturePixels -Bitmap $bImage

        $differing = 0
        $outData = $null
        $outStride = 0
        $outBytes = $null
        if ($writeOut) {
            $outImage = [System.Drawing.Bitmap]::new($boxWidth * 2, $boxHeight, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
            $outRect = [System.Drawing.Rectangle]::new(0, 0, $outImage.Width, $outImage.Height)
            $outData = $outImage.LockBits($outRect, [System.Drawing.Imaging.ImageLockMode]::WriteOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
            $outStride = $outData.Stride
            $outBytes = [byte[]]::new($outStride * $boxHeight)
        }
        try {
            for ($y = 0; $y -lt $boxHeight; $y++) {
                $aRow = ($aTop + $y) * $aPixels.Stride
                $bRow = ($bTop + $y) * $bPixels.Stride
                $outRow = $y * $outStride
                for ($x = 0; $x -lt $boxWidth; $x++) {
                    $aAt = $aRow + ($aLeft + $x) * 4
                    $bAt = $bRow + ($bLeft + $x) * 4

                    $same = $aPixels.Bytes[$aAt] -eq $bPixels.Bytes[$bAt] -and
                        $aPixels.Bytes[$aAt + 1] -eq $bPixels.Bytes[$bAt + 1] -and
                        $aPixels.Bytes[$aAt + 2] -eq $bPixels.Bytes[$bAt + 2] -and
                        $aPixels.Bytes[$aAt + 3] -eq $bPixels.Bytes[$bAt + 3]

                    if (-not $same) {
                        $differing++
                    }

                    if ($writeOut) {
                        $outAAt = $outRow + $x * 4
                        $outBAt = $outRow + ($boxWidth + $x) * 4
                        if ($same) {
                            for ($i = 0; $i -lt 4; $i++) {
                                $outBytes[$outAAt + $i] = $aPixels.Bytes[$aAt + $i]
                                $outBytes[$outBAt + $i] = $bPixels.Bytes[$bAt + $i]
                            }
                        }
                        else {
                            for ($i = 0; $i -lt 4; $i++) {
                                $outBytes[$outAAt + $i] = $magenta[$i]
                                $outBytes[$outBAt + $i] = $magenta[$i]
                            }
                        }
                    }
                }
            }

            if ($writeOut) {
                [System.Runtime.InteropServices.Marshal]::Copy($outBytes, 0, $outData.Scan0, $outBytes.Length)
            }
        }
        finally {
            if ($null -ne $outData) {
                $outImage.UnlockBits($outData)
            }
        }

        if ($writeOut) {
            $outImage.Save($OutPath, [System.Drawing.Imaging.ImageFormat]::Png)
        }
    }
    finally {
        if ($null -ne $aImage) { $aImage.Dispose() }
        if ($null -ne $bImage) { $bImage.Dispose() }
        if ($null -ne $outImage) { $outImage.Dispose() }
    }

    return $differing
}

# Scan a player PC's logs for known error patterns.
function Find-PcLogErrors {
    param([string]$UserDataDir)

    $logsDir = Join-Path $UserDataDir 'logs'
    $hits = [System.Collections.Generic.List[string]]::new()
    if (-not (Test-Path -LiteralPath $logsDir)) {
        return $hits.ToArray()
    }

    $pattern = "can't make|doesn't have|made a picture|\[error\]|exception"
    $logFiles = Get-ChildItem -LiteralPath $logsDir -Filter '*.log' -File
    foreach ($log in $logFiles) {
        $matches = Select-String -LiteralPath $log.FullName -Pattern $pattern
        foreach ($m in $matches) {
            $hits.Add("$($log.Name):$($m.LineNumber): $($m.Line.Trim())")
        }
    }

    return $hits.ToArray()
}

# Run the single-process pixel check for one scene.
function Invoke-PixelCheck {
    param(
        $SceneData,
        [string]$RunDir,
        [string]$SaveFile,
        [string]$ModsDir,
        [string]$SourceSettingsDir,
        [string]$TimelineOverride
    )

    $failures = [System.Collections.Generic.List[string]]::new()
    $settingsDir = Join-Path $RunDir 'settings'
    $checkDir = Join-Path $RunDir 'check'
    $compareDir = Join-Path $RunDir 'compare'
    $inputFile = Join-Path $RunDir 'pixel.input'
    $timelineFile = Join-Path $RunDir 'timeline.jsonl'
    $saveStore = Join-Path $RunDir 'saves.db'
    $serverLog = Join-Path $RunDir 'pixel-server.log'

    Copy-SceneSettings -SourceSettingsDir $SourceSettingsDir -TargetSettingsDir $settingsDir -Settings $SceneData.Settings
    Ensure-Directory -Path $checkDir
    Ensure-Directory -Path $compareDir

    [System.IO.File]::WriteAllLines($inputFile, $SceneData.PixelLines, [System.Text.UTF8Encoding]::new($false))

    if (-not [string]::IsNullOrWhiteSpace($TimelineOverride)) {
        Copy-Item -LiteralPath $TimelineOverride -Destination $timelineFile -Force
    }
    else {
        Write-MinimalTimeline -Path $timelineFile -EndFrame ($SceneData.LastFrame + 60)
    }

    $serverArgs = [System.Collections.Generic.List[string]]::new()
    foreach ($item in @(
        '--out', $RunDir,
        '--rom', $Rom,
        '--game-assembly', $GameAssembly,
        '--timeline', $timelineFile,
        '--games', '1',
        '--frames', "$($SceneData.LastFrame + 60)",
        '--start-save', $SaveFile,
        '--mods', $ModsDir,
        '--settings', $settingsDir,
        '--save-store', $saveStore,
        '--input', "p1@1", $inputFile,
        '--check-screen', "p1@1-$($SceneData.LastFrame)", $checkDir
    )) {
        $serverArgs.Add($item)
    }

    Write-Host "  Running pixel check server..."
    $psi = New-ServerProcessStartInfo -Arguments $serverArgs.ToArray() -Looks $SceneData.Looks -Month $SceneData.Month -RedirectOutput $true
    $logged = Start-LoggedProcess -StartInfo $psi -LogPath $serverLog
    try {
        $logged.Process.WaitForExit()
        if ($logged.Process.ExitCode -ne 0) {
            $failures.Add("Pixel check server exited with code $($logged.Process.ExitCode).")
        }
    }
    finally {
    }

    $framesDir = Join-Path $checkDir 'frames'
    $rebuiltDir = Join-Path $checkDir 'rebuilt'
    $csvPath = Join-Path $compareDir 'list.csv'
    $shotFramesArg = ($SceneData.Shots | ForEach-Object { [string]$_.Frame }) -join ','

    Write-Host "  Running frame-compare..."
    $fcArgs = @($framesDir, $rebuiltDir, $compareDir, '--list', $csvPath)
    if (-not [string]::IsNullOrWhiteSpace($shotFramesArg)) {
        $fcArgs += @('--png', $shotFramesArg)
    }
    & $FrameCompare @fcArgs | Out-Host
    if ($LASTEXITCODE -ne 0) {
        $failures.Add("frame-compare.exe exited with code $LASTEXITCODE.")
    }

    $diffByFrame = @{}
    if (-not (Test-Path -LiteralPath $csvPath)) {
        $failures.Add("Missing frame-compare output: $csvPath")
    }
    else {
        $csvResult = Read-FrameCompareCsv -CsvPath $csvPath
        $diffByFrame = $csvResult.DiffByFrame
        foreach ($nz in $csvResult.NonZeroFrames) {
            $failures.Add("Pixel mismatch: $nz")
        }
    }

    return [PSCustomObject]@{
        Failures    = $failures.ToArray()
        CompareDir  = $compareDir
        DiffByFrame = $diffByFrame
    }
}

# Run the networked two-PC test for one scene.
function Invoke-RealPcRun {
    param(
        $SceneData,
        [string]$RunDir,
        [string]$CompareDir,
        [string]$SaveFile,
        [string]$WatcherSaveFile,
        [string]$ModsDir,
        [string]$ClientModsDir
    )

    $failures = [System.Collections.Generic.List[string]]::new()
    $settingsDir = Join-Path $RunDir 'settings'
    $pcServerOut = Join-Path $RunDir 'pc-server'
    $pcSaveStore = Join-Path $RunDir 'pc-saves.db'
    $serverLog = Join-Path $RunDir 'server.log'

    Ensure-Directory -Path $pcServerOut

    $port = Get-FreeTcpPort
    $serverArgs = [System.Collections.Generic.List[string]]::new()
    foreach ($item in @(
        '--out', $pcServerOut,
        '--rom', $Rom,
        '--game-assembly', $GameAssembly,
        '--timeline', (Join-Path $RunDir 'timeline.jsonl'),
        '--listen', "$port",
        '--games', '0',
        '--start-save-for', 'a', $SaveFile,
        '--start-save-for', 'b', $WatcherSaveFile,
        '--mods', $ModsDir,
        '--settings', $settingsDir,
        '--save-store', $pcSaveStore,
        '--server-id', 'cosmetics-test'
    )) {
        $serverArgs.Add($item)
    }

    Write-Host "  Starting networked server on port $port..."
    $psi = New-ServerProcessStartInfo -Arguments $serverArgs.ToArray() -Looks $SceneData.Looks -Month $SceneData.Month -RedirectOutput $true
    $loggedServer = Start-LoggedProcess -StartInfo $psi -LogPath $serverLog

    try {
        # Wait up to 120 seconds for the server to report its listening port and certificate.
        $cert = ''
        $deadline = [DateTime]::UtcNow.AddSeconds(120)
        while ([DateTime]::UtcNow -lt $deadline) {
            if (Test-Path -LiteralPath $serverLog) {
                $logText = Get-Content -LiteralPath $serverLog -Raw -ErrorAction SilentlyContinue
                if ($logText -match 'Taking players on port (\d+), certificate ([0-9a-fA-F]+)\.') {
                    $port = [int]$Matches[1]
                    $cert = $Matches[2]
                    break
                }
            }
            if ($loggedServer.Process.HasExited) {
                $failures.Add("Networked server exited early with code $($loggedServer.Process.ExitCode).")
                break
            }
            Start-Sleep -Milliseconds 250
        }

        if ([string]::IsNullOrWhiteSpace($cert) -and $failures.Count -eq 0) {
            $failures.Add('Timed out waiting 120s for server to start listening.')
        }

        if ($failures.Count -eq 0) {
            # Every step spends its first picture getting started, so a script's step count adds as many frames.
            # Player A can also spend up to 900 frames waiting on each shot's picture (a wait gives up just past
            # 900), and player B screenshots every 10 frames to 1500 frames past the scene's last frame, so B needs
            # about one step per 10 frames there.
            $stepFrames = $SceneData.ScriptStepsA.Count
            $bStepFrames = $SceneData.ScriptStepsB.Count
            $untilFrame = [Math]::Max(
                $SceneData.LastFrame + 60 + $stepFrames + (900 * $SceneData.Shots.Count),
                $SceneData.LastFrame + 1500 + $bStepFrames)
            $timeoutFrames = $untilFrame + 60 + $SceneData.Shots.Count
            $botProcs = @{}

            foreach ($player in @('a', 'b')) {
                $pcOut = Join-Path $RunDir "pc-$player"
                $pcUd = Join-Path $pcOut 'ud'
                $pcMods = Join-Path $pcUd 'mods'
                $scriptPath = Join-Path $RunDir "pc-$player.script.json"

                Ensure-Directory -Path $pcOut
                Ensure-Directory -Path $pcMods

                Get-ChildItem -LiteralPath $ClientModsDir -File | ForEach-Object {
                    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $pcMods $_.Name) -Force
                }
                Get-ChildItem -LiteralPath $ModsDir -Filter '*.zip' -File | ForEach-Object {
                    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $pcMods $_.Name) -Force
                }

                # The script's waitPicture names the pixel check's own picture of the frame; put it beside the script
                if ($player -eq 'a') {
                    foreach ($shot in $SceneData.Shots) {
                        $source = Join-Path $CompareDir $shot.Image
                        if (Test-Path -LiteralPath $source) {
                            Copy-Item -LiteralPath $source -Destination (Join-Path $RunDir $shot.Image) -Force
                        }
                        else {
                            $failures.Add("Missing pixel-check picture $($shot.Image) for shot '$($shot.Name)'.")
                        }
                    }
                }

                $steps = if ($player -eq 'a') { $SceneData.ScriptStepsA } else { $SceneData.ScriptStepsB }
                Write-SceneScript -Path $scriptPath -Name "pc-$player-$($SceneData.Name)" -TimeoutFrames $timeoutFrames -Steps $steps

                $serverUrl = "127.0.0.1:${port}/${cert}/${player}/${player}/0"
                $botArgs = @(
                    '--script', $scriptPath,
                    '--game', $GameId,
                    '--rom', $Rom,
                    '--game-assembly', $GameAssembly,
                    '--user-data', $pcUd,
                    '--server', $serverUrl
                )

                $botPsi = [System.Diagnostics.ProcessStartInfo]::new($Bot)
                foreach ($a in $botArgs) {
                    $botPsi.ArgumentList.Add($a)
                }
                $botPsi.UseShellExecute = $false
                $botPsi.CreateNoWindow = $true

                $botProc = [System.Diagnostics.Process]::new()
                $botProc.StartInfo = $botPsi
                $null = $botProc.Start()
                $botProcs[$player] = $botProc

                # Both PCs start together; player B screenshots every 10 frames past A's last, so the runner can
                # match each of A's shots to B's picture written closest in time.
            }

            $timeoutMs = [int]((2 * $untilFrame / 60.0 + 120) * 1000)
            $waitDeadline = [DateTime]::UtcNow.AddMilliseconds($timeoutMs)

            foreach ($player in @('a', 'b')) {
                $proc = $botProcs[$player]
                $pcUd = Join-Path $RunDir "pc-$player\ud"
                $remainingMs = [int][Math]::Max(0, ($waitDeadline - [DateTime]::UtcNow).TotalMilliseconds)
                if (-not $proc.WaitForExit($remainingMs)) {
                    Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
                    $failures.Add("Player $player bot timed out after $([int]($timeoutMs / 1000))s.")
                }
                else {
                    $resultFile = Find-ScenarioResult -UserDataDir $pcUd
                    if ($null -eq $resultFile) {
                        $failures.Add("Player $player bot exited with code $($proc.ExitCode) and wrote no result.json under $pcUd.")
                    }
                    else {
                        $result = Get-Content -LiteralPath $resultFile.FullName -Raw | ConvertFrom-Json
                        $failure = Get-ScenarioFailure -Result $result
                        if ($null -ne $failure) {
                            $failures.Add("Player $player script failed: $failure")
                        }

                        # An optional wait that never matched means that PC never showed what the server drew. The host
                        # puts each log line after "[frame] ", so the message is matched wherever it starts.
                        if ($player -eq 'a' -and $result.PSObject.Properties['log']) {
                            foreach ($line in $result.log) {
                                foreach ($shot in $SceneData.Shots) {
                                    if ($line -like "*no picture matched $($shot.Image) within*") {
                                        $failures.Add("Player A did not reach shot '$($shot.Name)': $line")
                                    }
                                }
                            }
                        }
                    }
                }

                $logErrors = Find-PcLogErrors -UserDataDir $pcUd
                foreach ($errLine in $logErrors) {
                    $failures.Add("Player $player log: $errLine")
                }
            }
        }
    }
    finally {
        if (-not $loggedServer.Process.HasExited) {
            Stop-Process -Id $loggedServer.Process.Id -Force -ErrorAction SilentlyContinue
        }
    }

    return [PSCustomObject]@{
        Failures     = $failures.ToArray()
        PcAScenarios = Join-Path $RunDir 'pc-a\ud\scenarios'
        PcBScenarios = Join-Path $RunDir 'pc-b\ud\scenarios'
    }
}

# Write results.txt and report.html in the output directory.
function Write-TestReport {
    param(
        [string]$OutDir,
        [array]$SceneResults,
        [bool]$IsSkipPc
    )

    $resultsTxtPath = Join-Path $OutDir 'results.txt'
    $resultLines = [System.Collections.Generic.List[string]]::new()
    foreach ($sr in $SceneResults) {
        if ($sr.Failures.Count -eq 0) {
            $resultLines.Add("$($sr.Name): PASS")
        }
        else {
            $resultLines.Add("$($sr.Name): FAIL " + ($sr.Failures -join '; '))
        }
    }
    [System.IO.File]::WriteAllLines($resultsTxtPath, $resultLines, [System.Text.UTF8Encoding]::new($false))

    $sb = [System.Text.StringBuilder]::new()
    $null = $sb.AppendLine('<!DOCTYPE html>')
    $null = $sb.AppendLine('<html lang="en"><head><meta charset="utf-8"><title>Expansion Cosmetics Server Test Report</title>')
    $null = $sb.AppendLine('<style>body{font-family:Segoe UI,Arial,sans-serif;margin:24px;background:#18181b;color:#f4f4f5;}h1,h2{margin-bottom:8px;}.pass{color:#4ade80;font-weight:bold;}.fail{color:#f87171;font-weight:bold;}table{border-collapse:collapse;width:100%;margin-bottom:24px;}th,td{border:1px solid #3f3f46;padding:8px;vertical-align:top;text-align:left;}img{max-width:480px;height:auto;image-rendering:pixelated;border:1px solid #52525b;}.errors{background:#27272a;padding:12px;border-left:4px solid #f87171;margin-bottom:16px;white-space:pre-wrap;}</style>')
    $null = $sb.AppendLine('</head><body>')
    $null = $sb.AppendLine('<h1>Expansion Cosmetics Server Test Report</h1>')

    foreach ($sr in $SceneResults) {
        $statusClass = if ($sr.Failures.Count -eq 0) { 'pass' } else { 'fail' }
        $statusText = if ($sr.Failures.Count -eq 0) { 'PASS' } else { 'FAIL' }
        $encName = [System.Net.WebUtility]::HtmlEncode($sr.Name)

        $null = $sb.AppendLine("<h2>$encName - <span class=""$statusClass"">$statusText</span></h2>")
        if ($sr.Failures.Count -gt 0) {
            $encFailures = [System.Net.WebUtility]::HtmlEncode(($sr.Failures -join "`n"))
            $null = $sb.AppendLine("<div class=""errors"">$encFailures</div>")
        }

        $null = $sb.AppendLine('<table><thead><tr><th>Shot</th><th>Diff Pixels</th><th>Pixel Check</th>')
        if (-not $IsSkipPc) {
            $null = $sb.AppendLine('<th>Player A (PC)</th><th>Player B (PC)</th><th>B Picture (gap)</th>')
            if ($sr.WatcherCompare) {
                $null = $sb.AppendLine('<th>Watcher Diff</th><th>B Sees A</th>')
            }
        }
        $null = $sb.AppendLine('</tr></thead><tbody>')

        foreach ($shot in $sr.Shots) {
            $encShot = [System.Net.WebUtility]::HtmlEncode($shot.Name)
            $encDiff = [System.Net.WebUtility]::HtmlEncode([string]$shot.DiffPixels)

            $null = $sb.AppendLine("<tr><td><strong>$encShot</strong><br>Frame $($shot.Frame)</td><td>$encDiff</td>")
            foreach ($imgRel in @($shot.PixelPngRel)) {
                if ([string]::IsNullOrWhiteSpace($imgRel)) {
                    $null = $sb.AppendLine('<td><em>Missing</em></td>')
                }
                else {
                    $encImg = [System.Net.WebUtility]::HtmlEncode($imgRel)
                    $null = $sb.AppendLine("<td><img src=""$encImg"" alt=""$encShot pixel check""></td>")
                }
            }
            if (-not $IsSkipPc) {
                foreach ($imgRel in @($shot.PcAPngRel, $shot.PcBPngRel)) {
                    if ([string]::IsNullOrWhiteSpace($imgRel)) {
                        $null = $sb.AppendLine('<td><em>Missing</em></td>')
                    }
                    else {
                        $encImg = [System.Net.WebUtility]::HtmlEncode($imgRel)
                        $null = $sb.AppendLine("<td><img src=""$encImg"" alt=""$encShot pc""></td>")
                    }
                }
                if ([string]::IsNullOrWhiteSpace($shot.BPicture)) {
                    $null = $sb.AppendLine('<td><em>Missing</em></td>')
                }
                else {
                    $encBPicture = [System.Net.WebUtility]::HtmlEncode($shot.BPicture)
                    $null = $sb.AppendLine("<td>$encBPicture</td>")
                }
                if ($sr.WatcherCompare) {
                    $encWatcher = [System.Net.WebUtility]::HtmlEncode([string]$shot.WatcherDiff)
                    $null = $sb.AppendLine("<td>$encWatcher</td>")
                    if ([string]::IsNullOrWhiteSpace($shot.ComparePngRel)) {
                        $null = $sb.AppendLine('<td><em>Missing</em></td>')
                    }
                    else {
                        $encImg = [System.Net.WebUtility]::HtmlEncode($shot.ComparePngRel)
                        $null = $sb.AppendLine("<td><img src=""$encImg"" alt=""$encShot watcher compare""></td>")
                    }
                }
            }
            $null = $sb.AppendLine('</tr>')
        }
        $null = $sb.AppendLine('</tbody></table>')
    }

    $null = $sb.AppendLine('</body></html>')
    $reportPath = Join-Path $OutDir 'report.html'
    [System.IO.File]::WriteAllText($reportPath, $sb.ToString(), [System.Text.UTF8Encoding]::new($false))
}

# --- Main ---

$testsServerDir = $PSScriptRoot
$repoRoot = Split-Path -Parent (Split-Path -Parent $testsServerDir)
$savesJsonDir = Join-Path $testsServerDir 'saves'
$scenesDir = Join-Path $testsServerDir 'scenes'
$settingsSourceDir = Join-Path $testsServerDir 'settings'
$pathsFile = Join-Path $testsServerDir 'paths.local.psd1'

# Fill in any path not passed on the command line from paths.local.psd1 so personal paths stay out of the repo.
$localPaths = @{}
if (Test-Path -LiteralPath $pathsFile) {
    $localPaths = Import-PowerShellDataFile -Path $pathsFile
}

$requiredPathKeys = @('Server', 'Bot', 'Viewer', 'FrameCompare', 'Rom', 'GameAssembly', 'BaseSave', 'ServerMods')
$missingPaths = [System.Collections.Generic.List[string]]::new()
foreach ($key in $requiredPathKeys) {
    $currentValue = [string](Get-Variable -Name $key -ValueOnly)
    if ([string]::IsNullOrWhiteSpace($currentValue)) {
        if ($localPaths.ContainsKey($key) -and -not [string]::IsNullOrWhiteSpace([string]$localPaths[$key])) {
            Set-Variable -Name $key -Value ([string]$localPaths[$key])
        }
        else {
            $missingPaths.Add($key)
        }
    }
}

if ($missingPaths.Count -gt 0) {
    $paramList = ($missingPaths | ForEach-Object { "-$_" }) -join ', '
    throw "Missing required path setting(s): $($missingPaths -join ', '). Set them in $pathsFile or pass them as parameters ($paramList)."
}

if ([string]::IsNullOrWhiteSpace($Out) -and $localPaths.ContainsKey('Out') -and -not [string]::IsNullOrWhiteSpace([string]$localPaths['Out'])) {
    $Out = [string]$localPaths['Out']
}

if ([string]::IsNullOrWhiteSpace($ClientMods) -and $localPaths.ContainsKey('ClientMods') -and -not [string]::IsNullOrWhiteSpace([string]$localPaths['ClientMods'])) {
    $ClientMods = [string]$localPaths['ClientMods']
}
if ([string]::IsNullOrWhiteSpace($ClientMods)) {
    $ClientMods = Join-Path (Split-Path -Parent $Server) 'server-mods'
}

$notFound = [System.Collections.Generic.List[string]]::new()
foreach ($key in @($requiredPathKeys + 'ClientMods')) {
    $value = [string](Get-Variable -Name $key -ValueOnly)
    if (-not (Test-Path -LiteralPath $value)) {
        $notFound.Add("$key not found: $value")
    }
}
if ($notFound.Count -gt 0) {
    throw ($notFound -join [Environment]::NewLine)
}
if ([string]::IsNullOrWhiteSpace($Out)) {
    $stamp = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss')
    $Out = Join-Path ([System.IO.Path]::GetTempPath()) (Join-Path 'character-items-server-test' $stamp)
}

Ensure-Directory -Path $Out

# Discover scenes to run before building so invalid -Scene names fail immediately.
$sceneFiles = @(if ([string]::IsNullOrWhiteSpace($Scene)) {
    Get-ChildItem -LiteralPath $scenesDir -Filter '*.scene' -File | Sort-Object Name
}
else {
    $targetFileName = if ($Scene.EndsWith('.scene', [System.StringComparison]::OrdinalIgnoreCase)) { $Scene } else { "$Scene.scene" }
    $targetPath = Join-Path $scenesDir $targetFileName
    if (-not (Test-Path -LiteralPath $targetPath)) {
        throw "Scene file not found: $targetPath"
    }
    Get-Item -LiteralPath $targetPath
})

if ($sceneFiles.Count -eq 0) {
    throw "No .scene files found in $scenesDir."
}

$modsDir = Build-ModAndStageMods -RepoRoot $repoRoot -OutDir $Out -ServerModsDir $ServerMods
$savesOutDir = Build-StartSaves -SavesJsonDir $savesJsonDir -OutDir $Out -ModsDir $modsDir

$allSceneResults = [System.Collections.Generic.List[object]]::new()
$anyFailed = $false

foreach ($sceneFile in $sceneFiles) {
    $sceneData = ConvertFrom-SceneFile -ScenePath $sceneFile.FullName
    Write-Host "Running scene '$($sceneData.Name)'..."

    $runDir = Join-Path $Out "runs\$($sceneData.Name)"
    Ensure-Directory -Path $runDir

    $saveFile = Join-Path $savesOutDir "$($sceneData.SaveName).admgsave"
    if (-not (Test-Path -LiteralPath $saveFile)) {
        throw "Start save not found for scene '$($sceneData.Name)': $saveFile"
    }

    $failures = [System.Collections.Generic.List[string]]::new()
    $pixelResult = Invoke-PixelCheck -SceneData $sceneData -RunDir $runDir -SaveFile $saveFile -ModsDir $modsDir -SourceSettingsDir $settingsSourceDir -TimelineOverride $Timeline
    foreach ($f in $pixelResult.Failures) {
        $failures.Add($f)
    }

    $pcResult = $null
    if (-not $SkipPc) {
        $pcResult = Invoke-RealPcRun -SceneData $sceneData -RunDir $runDir -CompareDir $pixelResult.CompareDir -SaveFile $saveFile -WatcherSaveFile (Join-Path $savesOutDir "$($sceneData.WatcherName).admgsave") -ModsDir $modsDir -ClientModsDir $ClientMods
        foreach ($f in $pcResult.Failures) {
            $failures.Add($f)
        }
    }

    $shotRows = [System.Collections.Generic.List[object]]::new()
    $hasWatcherCompare = -not $SkipPc -and $null -ne $pcResult -and $null -ne $sceneData.WatcherOffset
    foreach ($shot in $sceneData.Shots) {
        $pixelPng = Find-FramePng -SearchRoot $pixelResult.CompareDir -Frame $shot.Frame
        if ($null -eq $pixelPng) {
            $failures.Add("Missing pixel-check PNG for shot '$($shot.Name)' (frame $($shot.Frame)).")
        }

        $pcAPng = $null
        $pcBPng = $null
        $bPicture = ''
        # Does B's PC draw A the way A's own PC does? A moves in the walking and riding shots, and the two PCs'
        # pictures aren't taken at the same instant, so those shots are left out.
        $isComparedShot = $hasWatcherCompare -and $shot.Name -notmatch '-(walking|riding)$'
        $watcherDiff = 'not compared'
        $comparePng = $null

        if (-not $SkipPc -and $null -ne $pcResult) {
            $pcAPng = Find-ShotPng -SearchRoot $pcResult.PcAScenarios -Name $shot.Name
            if ($null -eq $pcAPng) {
                $failures.Add("Missing Player A PC PNG for shot '$($shot.Name)'.")
                if ($isComparedShot) {
                    $watcherDiff = 'missing picture'
                }
            }
            else {
                $aTime = (Get-Item -LiteralPath $pcAPng).LastWriteTimeUtc
                if ($isComparedShot) {
                    # The two bots' file times can drift by up to ~2 seconds, so check every B picture within 2500 ms
                    # and pick the one that best matches A (fewest differing pixels, ties broken by closest time).
                    $candidates = @(Find-BPicturesNear -SearchRoot $pcResult.PcBScenarios -When $aTime -WindowMs 2500)
                    if ($candidates.Count -eq 0) {
                        $failures.Add("Player B has no picture near shot '$($shot.Name)'")
                        $watcherDiff = 'missing picture'
                    }
                    else {
                        $best = $null
                        $bestDiff = $null
                        foreach ($cand in $candidates) {
                            $diff = Compare-WatcherPicture -APath $pcAPng -BPath $cand.File.FullName `
                                -Dx $sceneData.WatcherOffset.Dx -Dy $sceneData.WatcherOffset.Dy
                            if ($null -eq $bestDiff -or $diff -lt $bestDiff -or ($diff -eq $bestDiff -and $cand.GapMs -lt $best.GapMs)) {
                                $best = $cand
                                $bestDiff = $diff
                            }
                        }

                        $gapMs = [int][math]::Round($best.GapMs)
                        $bPicture = "$($best.File.BaseName) ($gapMs ms, $($candidates.Count) compared)"
                        $pcBPng = Join-Path $runDir "pc-b-$($shot.Name).png"
                        Copy-Item -LiteralPath $best.File.FullName -Destination $pcBPng -Force

                        $comparePng = Join-Path $runDir "pc-compare-$($shot.Name).png"
                        $watcherDiff = Compare-WatcherPicture -APath $pcAPng -BPath $pcBPng `
                            -Dx $sceneData.WatcherOffset.Dx -Dy $sceneData.WatcherOffset.Dy -OutPath $comparePng
                        # A scene can allow a share of the box to differ, where what's behind A moves on each game's own clock
                        $allowed = [math]::Floor($script:WatcherBoxPixels * $sceneData.WatcherTolerance / 100)
                        if ($watcherDiff -gt $allowed) {
                            $failures.Add("Player B sees A differently in shot '$($shot.Name)': $watcherDiff pixels")
                        }
                    }
                }
                else {
                    # Both bots run on this PC, so for uncompared shots pick B's picture written closest to A's shot file.
                    # A copy goes in the scene's run folder so the report's link stays short.
                    $closest = Find-ClosestBPicture -SearchRoot $pcResult.PcBScenarios -When $aTime
                    if ($null -eq $closest) {
                        $failures.Add("Missing Player B PC PNG for shot '$($shot.Name)'.")
                    }
                    else {
                        $gapMs = [int][math]::Round($closest.GapMs)
                        $bPicture = "$($closest.File.BaseName) ($gapMs ms)"
                        if ($closest.GapMs -gt 2500) {
                            $failures.Add("Player B has no picture near shot '$($shot.Name)'")
                        }
                        $pcBPng = Join-Path $runDir "pc-b-$($shot.Name).png"
                        Copy-Item -LiteralPath $closest.File.FullName -Destination $pcBPng -Force
                    }
                }
            }
        }

        $frameKey = [string]$shot.Frame
        $diffCount = if ($pixelResult.DiffByFrame.ContainsKey($frameKey)) { $pixelResult.DiffByFrame[$frameKey] } else { 'unknown' }

        $shotRows.Add([PSCustomObject]@{
            Name          = $shot.Name
            Frame         = $shot.Frame
            DiffPixels    = $diffCount
            PixelPngRel   = $(Get-ReportPath -Path $pixelPng)
            PcAPngRel     = $(Get-ReportPath -Path $pcAPng)
            PcBPngRel     = $(Get-ReportPath -Path $pcBPng)
            WatcherDiff   = $watcherDiff
            ComparePngRel = $(Get-ReportPath -Path $comparePng)
            BPicture      = $bPicture
        })
    }

    if ($failures.Count -gt 0) {
        $anyFailed = $true
    }

    $allSceneResults.Add([PSCustomObject]@{
        Name           = $sceneData.Name
        Failures       = $failures.ToArray()
        Shots          = $shotRows.ToArray()
        WatcherCompare = $hasWatcherCompare
    })
}

Write-TestReport -OutDir $Out -SceneResults $allSceneResults.ToArray() -IsSkipPc ([bool]$SkipPc)

Write-Host "Report written to $(Join-Path $Out 'report.html')"
Write-Host "Results written to $(Join-Path $Out 'results.txt')"

if ($anyFailed) {
    exit 1
}
exit 0
