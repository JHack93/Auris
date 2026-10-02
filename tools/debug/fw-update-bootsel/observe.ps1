<#
    Spike fw-update-bootsel: what Windows sees while the Pod sits in the boot ROM's loader.
    Lists every present RP2350 boot ROM device (VID 2E8A) and Auris Pod (VID 1209, PID 4155), with the
    driver service bound to it, and any drive letter the loader exposed. Read-only.
#>
$devices = Get-PnpDevice -PresentOnly | Where-Object { $_.InstanceId -match 'VID_2E8A|VID_1209&PID_4155' }
if (-not $devices) { Write-Host 'No RP2350 loader and no Auris Pod present.' -ForegroundColor Yellow; return }

$devices | ForEach-Object {
    $service = (Get-PnpDeviceProperty -InstanceId $_.InstanceId -KeyName 'DEVPKEY_Device_Service' -ErrorAction SilentlyContinue).Data
    [pscustomobject]@{
        Status     = $_.Status
        Class      = $_.Class
        Name       = $_.FriendlyName
        Service    = $service
        InstanceId = $_.InstanceId
    }
} | Format-Table -AutoSize -Wrap

$drives = Get-Volume | Where-Object { $_.FileSystemLabel -match 'RP2350|RPI-RP2' }
if ($drives) { Write-Host "Loader drive present: $($drives.DriveLetter -join ', ') (expected none - MSD should be disabled)" -ForegroundColor Yellow }
else { Write-Host 'No loader drive (as expected with MSD disabled).' -ForegroundColor Green }
