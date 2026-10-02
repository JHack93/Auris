# Opens the brick's USB serial console: prints what it says, sends each key pressed (b, u, r, s, x). Ctrl+C quits.
# Waits for the port to appear, and reopens it after the brick reboots.
param([int]$BaudRate = 115200)

function Find-Port {
    Get-CimInstance Win32_PnPEntity |
        Where-Object { $_.PNPDeviceID -like 'USB\VID_2E8A&PID_0009*' -and $_.Name -match '\((COM\d+)\)' } |
        ForEach-Object { $Matches[1] } | Select-Object -First 1
}

Write-Host "fw-update-tbyb console - keys: b buy, u loader, r reboot, s settings (raw), x settings (XIP). Ctrl+C quits."
$waiting = $false
while ($true) {
    $name = Find-Port
    if (-not $name) {
        if (-not $waiting) { Write-Host "--- waiting for the brick's serial port (USB\VID_2E8A&PID_0009) ---"; $waiting = $true }
        Start-Sleep -Milliseconds 500
        continue
    }
    $waiting = $false
    $port = New-Object System.IO.Ports.SerialPort $name, $BaudRate
    $port.DtrEnable = $true
    try {
        $port.Open()
        Write-Host "--- $name open ---"
        while ($true) {
            if ($port.BytesToRead -gt 0) { Write-Host -NoNewline $port.ReadExisting() }
            if ([Console]::KeyAvailable) { $port.Write([string][Console]::ReadKey($true).KeyChar) }
            Start-Sleep -Milliseconds 20
        }
    } catch {
        Write-Host "--- $name closed ---"
    } finally {
        $port.Dispose()
    }
}
