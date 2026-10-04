<#
    Auris Setup — the provisioning steps an installer must perform once, as Administrator
    (docs/setup/05-install-steps.md §5). Called by Auris-Setup.iss; also runnable by hand from an elevated
    PowerShell, which is the point of keeping it a script rather than inline installer code.

      provision.ps1 -Action Install   -ServiceExe <path> -InstallDir <path> [-MultiUser]
      provision.ps1 -Action Uninstall [-DeleteData]
      provision.ps1 -Action Stop
      provision.ps1 -Action RemoveUserData

    Each step is idempotent: re-running Install over an existing installation (upgrade, repair) converges on the
    same end state rather than failing on "already exists".
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Install', 'Uninstall', 'Stop', 'RemoveUserData')][string]$Action,
    [string]$ServiceExe,
    [string]$InstallDir,
    [switch]$MultiUser,
    [switch]$DeleteData
)

$ErrorActionPreference = 'Stop'

# Fixed by the code, not configurable: Program.cs (AddWindowsService), Nexus's ServiceStarter, LogFileSinkBinder.
$ServiceName = 'AurisService'
$ServiceAccount = "NT SERVICE\$ServiceName"
$DataRoot = Join-Path $env:ProgramData 'Auris'
$SettingsFile = Join-Path $DataRoot 'settings.json'

function Invoke-Sc {
    # sc.exe reports failure through its exit code and stdout, never an exception.
    $output = & sc.exe @args
    if ($LASTEXITCODE -ne 0) { throw "sc.exe $($args -join ' ') failed ($LASTEXITCODE): $output" }
    $output
}

function Stop-AurisService {
    $svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($null -eq $svc -or $svc.Status -eq 'Stopped') { return }
    Stop-Service -Name $ServiceName -Force
    $svc.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
}

function Install-AurisService {
    if (-not (Test-Path $ServiceExe)) { throw "Service executable not found: $ServiceExe" }
    $binPath = "`"$ServiceExe`""

    if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
        Invoke-Sc config $ServiceName binPath= $binPath start= auto obj= $ServiceAccount DisplayName= 'Auris Service' | Out-Null
    } else {
        # A virtual account needs no password, and sc grants it "Log on as a service" itself
        # (docs/service/10-security.md §10.7).
        Invoke-Sc create $ServiceName binPath= $binPath start= auto obj= $ServiceAccount DisplayName= 'Auris Service' | Out-Null
    }
    Invoke-Sc description $ServiceName 'Auris: mute and volume control for audio devices from Auris Pod.' | Out-Null
    # Restart on crash (5 s, 5 s, 30 s; counter resets after a day). Not polling — the SCM acts on process exit.
    Invoke-Sc failure $ServiceName reset= 86400 actions= restart/5000/restart/5000/restart/30000 | Out-Null
}

function Grant-ServiceControlToInteractiveUsers {
    # SERVICE_START (RP) and SERVICE_STOP (WP) for Interactive Users, so Auris Nexus can start a stopped service
    # without elevation (docs/nexus/03-lifecycle.md §3.4). Every other ACE is left as the SCM created it.
    $sddl = ((Invoke-Sc sdshow $ServiceName) -join '').Trim()
    $ace = [regex]::Match($sddl, '\(A;;([A-Z]*);;;IU\)')
    if ($ace.Success) {
        # SDDL rights are two-letter tokens; split into pairs so "RP" is never matched across a boundary.
        $rights = @([regex]::Matches($ace.Groups[1].Value, '..') | ForEach-Object { $_.Value })
        foreach ($right in 'RP', 'WP') {
            if ($rights -notcontains $right) { $rights += $right }
        }
        $sddl = $sddl.Replace($ace.Value, "(A;;$($rights -join '');;;IU)")
    } else {
        $newAce = '(A;;CCLCSWRPWPLOCRRC;;;IU)'
        $sIndex = $sddl.IndexOf('S:')
        $sddl = if ($sIndex -ge 0) { $sddl.Insert($sIndex, $newAce) } else { $sddl + $newAce }
    }
    Invoke-Sc sdset $ServiceName $sddl | Out-Null
}

function Initialize-DataDirectory {
    # docs/service/10-security.md §10.5: state and settings writable only by the service and Administrators;
    # interactive users read (Nexus reads logs\ directly, docs/setup/11-implementation.md §11). Inheritance from %ProgramData% is cut so its own
    # "Users: create files" ACE does not leak write access in.
    #
    # Explicit ACEs go on the root only; everything below is reset to inherit from it. Applying the root's grant
    # with /T instead (the first version of this) strips a pre-existing *file's* inherited ACEs and then fails to
    # grant it (OI)(CI) ACEs, which only mean something on a directory — leaving that file with an empty DACL
    # that nobody, the service included, can open. A leftover .lock from a console run hit exactly that.
    New-Item -ItemType Directory -Force -Path $DataRoot | Out-Null
    New-Item -ItemType Directory -Force -Path (Join-Path $DataRoot 'logs') | Out-Null
    & icacls.exe $DataRoot /inheritance:r `
        /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' "${ServiceAccount}:(OI)(CI)M" '*S-1-5-32-545:(OI)(CI)RX' /Q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls on $DataRoot failed ($LASTEXITCODE)" }
    & icacls.exe (Join-Path $DataRoot '*') /reset /T /C /Q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls /reset under $DataRoot failed ($LASTEXITCODE)" }

    Initialize-FirmwareStaging
}

function Initialize-FirmwareStaging {
    # firmware\ (docs/service/10-security.md §10.5, docs/nexus/11-updates.md §11): the inverse of logs\. Auris Nexus,
    # running as the interactive user, stages a downloaded image here and hands Service its path; the service account
    # only reads it. Interactive users may create files and change only their own (CREATOR OWNER), so one user cannot
    # replace another's staged image. Runs after the /reset above, which would otherwise put this folder back on
    # inheritance at every install.
    $staging = Join-Path $DataRoot 'firmware'
    New-Item -ItemType Directory -Force -Path $staging | Out-Null
    & icacls.exe $staging /inheritance:r `
        /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' "${ServiceAccount}:(OI)(CI)RX" `
        '*S-1-5-4:(CI)(RX,WD,AD)' '*S-1-3-0:(OI)(CI)(IO)M' /Q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls on $staging failed ($LASTEXITCODE)" }
}

function Clear-FirmwareStaging {
    # Nothing in firmware\ outlives the update it was staged for, and Service is stopped here, so no update is under
    # way: whatever is left (another user's file, a crashed Nexus's download) is of no use. Auris Nexus can only clear
    # its own user's files; this runs as an administrator and clears them all.
    $staging = Join-Path $DataRoot 'firmware'
    if (Test-Path $staging) {
        Get-ChildItem -LiteralPath $staging -Force | Remove-Item -Recurse -Force
    }
}

function Remove-ConsoleUserData {
    # Auris Nexus's data in the profile of the user at the console, for a clean install or an uninstall that deletes
    # saved data. Not from here directly: this script runs elevated, and with Windows 11's Administrator Protection an
    # elevated process does not see the user's real profile at all — a deletion from here reports success and removes
    # nothing (found 2026-10-04). So it runs as that user, with their ordinary rights, through a one-off scheduled task,
    # and is waited for. Other users' data is theirs and is left alone.
    $user = (Get-CimInstance Win32_ComputerSystem).UserName
    if (-not $user) {
        Write-Output 'No user at the console; no user data removed'
        return
    }

    # Nexus's own folder, retried while Nexus (just closed) or its WebView2 helpers still hold files; then Auris's
    # parent folder only if that left it empty — a developer's Debug and dev folders live beside it.
    $removal = @'
$nexus = Join-Path $env:LOCALAPPDATA 'Auris\Nexus'
for ($i = 0; $i -lt 15 -and (Test-Path -LiteralPath $nexus); $i++) {
    Remove-Item -LiteralPath $nexus -Recurse -Force -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $nexus) { Start-Sleep -Seconds 1 }
}
$parent = Join-Path $env:LOCALAPPDATA 'Auris'
if ((Test-Path -LiteralPath $parent) -and -not (Get-ChildItem -LiteralPath $parent -Force)) { Remove-Item -LiteralPath $parent -Force }
if (Test-Path -LiteralPath $nexus) { exit 1 } else { exit 0 }
'@
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($removal))
    $taskName = "Auris user data removal $([guid]::NewGuid().ToString('N'))"
    $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand $encoded"
    $principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
    Register-ScheduledTask -TaskName $taskName -Action $action -Principal $principal | Out-Null
    try {
        Start-ScheduledTask -TaskName $taskName
        $deadline = (Get-Date).AddSeconds(60)
        do {
            Start-Sleep -Milliseconds 500
            $info = Get-ScheduledTaskInfo -TaskName $taskName
        } while (((Get-ScheduledTask -TaskName $taskName).State -eq 'Running' -or $info.LastRunTime.Year -lt 2000) -and (Get-Date) -lt $deadline)

        switch ($info.LastTaskResult) {
            0 { Write-Output "Removed Auris Nexus's data for $user" }
            default { Write-Output "Auris Nexus's data for $user was not fully removed (result $($info.LastTaskResult))" }
        }
    }
    finally {
        Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
    }
}

function Protect-InstallDirectory {
    # The install folder holds the service binary and the (elevated-at-uninstall) uninstaller, so a user who can
    # write there can run code as the service, or as the next admin who uninstalls. Program Files already
    # prevents that and is left exactly as inherited; a folder elsewhere (e.g. D:\Auris, where Windows lets
    # Authenticated Users modify by default) gets Program Files' shape set explicitly.
    if (-not $InstallDir -or -not (Test-Path $InstallDir)) { throw "Install directory not found: $InstallDir" }

    $writeRights = [Security.AccessControl.FileSystemRights]'Write, AppendData, CreateFiles, CreateDirectories, Delete, DeleteSubdirectoriesAndFiles, ChangePermissions, TakeOwnership'
    # Everyone, Authenticated Users, Interactive, Users, and the creator-owner placeholder.
    $untrusted = 'S-1-1-0', 'S-1-5-11', 'S-1-5-4', 'S-1-5-32-545', 'S-1-3-0'
    # Rules read as SIDs directly: no name translation, which can throw on an orphaned account.
    $rules = (Get-Acl $InstallDir).GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])
    $exposed = $rules | Where-Object {
        $_.AccessControlType -eq 'Allow' -and ($_.FileSystemRights -band $writeRights) -and
        $untrusted -contains $_.IdentityReference.Value
    }
    if (-not $exposed) { return }

    Write-Output "Install directory $InstallDir is writable by non-administrators; restricting it"
    # SYSTEM, Administrators full; Users and ALL APPLICATION PACKAGES read/execute — what Program Files grants.
    & icacls.exe $InstallDir /inheritance:r `
        /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' '*S-1-15-2-1:(OI)(CI)RX' /Q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls on $InstallDir failed ($LASTEXITCODE)" }
    # Same reason as Initialize-DataDirectory: children inherit from the root, never get the root's grant via /T.
    & icacls.exe (Join-Path $InstallDir '*') /reset /T /C /Q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls /reset under $InstallDir failed ($LASTEXITCODE)" }
}

function Set-ConsoleSessionSetting {
    # The install-time bake of require-active-console-session (docs/service/10-security.md §10.2). Only this one
    # key is touched; everything else already in settings.json survives an upgrade untouched.
    $settings = if (Test-Path $SettingsFile) { Get-Content -Raw -Encoding UTF8 $SettingsFile | ConvertFrom-Json } else { [pscustomobject]@{ schemaVersion = 1 } }
    $value = -not $MultiUser.IsPresent
    if ($settings.PSObject.Properties.Name -contains 'requireActiveConsoleSession') {
        $settings.requireActiveConsoleSession = $value
    } else {
        $settings | Add-Member -NotePropertyName requireActiveConsoleSession -NotePropertyValue $value
    }
    # UTF-8 without BOM, like Service's own writer; PS 5.1's Set-Content would add one.
    [IO.File]::WriteAllText($SettingsFile, ($settings | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))
}

function Register-EventLogSource {
    # Registered under Application, where LogFileSinkBinder looks for it (docs/service/11-logging.md §11).
    if (-not [Diagnostics.EventLog]::SourceExists($ServiceName)) {
        New-EventLog -LogName Application -Source $ServiceName
    }
}

switch ($Action) {
    'Stop' {
        Stop-AurisService
    }
    'RemoveUserData' {
        Remove-ConsoleUserData
    }
    'Install' {
        Stop-AurisService
        Clear-FirmwareStaging
        Protect-InstallDirectory
        Install-AurisService
        Grant-ServiceControlToInteractiveUsers
        Initialize-DataDirectory
        Set-ConsoleSessionSetting
        Register-EventLogSource
        Start-Service -Name $ServiceName
    }
    'Uninstall' {
        Stop-AurisService
        if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) { Invoke-Sc delete $ServiceName | Out-Null }
        if ([Diagnostics.EventLog]::SourceExists($ServiceName)) { Remove-EventLog -Source $ServiceName }
        if ($DeleteData) {
            Remove-ConsoleUserData
            if (Test-Path $DataRoot) { Remove-Item -Recurse -Force $DataRoot }
        }
        else { Clear-FirmwareStaging }
    }
}
