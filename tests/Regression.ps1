# Offline checks for the Release build. Use Windows PowerShell (.NET Framework).
# Load the app's classes without running Main, starting a scan or configuring a port.
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot '..\bin\Release\net48\IPFinder.exe'
$app = [Reflection.Assembly]::LoadFrom((Resolve-Path $exe).Path)
$analyzer = $app.GetType('IPFinder.Analyzer')
$net = $app.GetType('IPFinder.NetConfig')
$first = '02:00:00:00:00:11'
$second = '02:00:00:00:00:22'
$router = '02:00:00:00:00:33'

function New-TestTable {
    return [Activator]::CreateInstance($app.GetType('IPFinder.DeviceTable'))
}

function Assert-Result([bool]$ok, [string]$description) {
    if (!$ok) { throw "Failed - $description" }
    Write-Output "Passed - $description"
}

# Replay the same 18 frames as the --parse check in REVIEW.md.
$table = New-TestTable
$table.SetOwn([string[]]@('02:00:00:00:00:02'), [string[]]@())
$reader = $app.GetType('IPFinder.PcapReader')
$interfaces = $null
$frames = $reader::Read((Join-Path $PSScriptRoot 'address-selection.pcap'), [ref]$interfaces)
foreach ($frame in $frames) { $analyzer::Frame($frame.Data, $table, $null) }
$devices = $table.Snapshot()
Assert-Result ($frames.Count -eq 18 -and $devices.Count -eq 4) 'Four devices in the original capture'
Assert-Result ($devices[0].PrimaryIp -eq '192.0.2.1' -and !$devices[0].OtherIps.Count) 'Routed unicast ignored'
Assert-Result ($devices[1].PrimaryIp -eq '198.51.100.64' -and $devices[1].OtherIps[0] -eq '198.51.100.65') 'ONVIF order'
Assert-Result ($devices[2].PrimaryIp -eq '198.51.100.20' -and !$devices[2].OtherIps.Count) 'Local multicast'
Assert-Result ($devices[3].PrimaryIp -eq '198.51.100.81' -and $devices[3].OtherIps[0] -eq '198.51.100.80') 'ARP announcement'

# Feed a forwarded multicast frame directly to the parser, before and after learning the router.
[byte[]]$forwarded = 1,0,94,1,2,3, 2,0,0,0,0,51, 8,0, 69,0,0,28,0,0,0,0,16,17,0,0,
                    198,51,100,44, 239,1,2,3, 19,136,19,136,0,8,0,0
$switch = New-TestTable
$analyzer::Frame($forwarded, $switch, $null)
Assert-Result ($switch.Snapshot().Count -eq 0) 'No phantom device from multicast'
$switch.Observe($router, '192.0.2.1', 'arp')

# Run the same timer check as the UI, with no second packet from the new address.
$bench = New-TestTable
$bench.NetInfo($first, '192.0.2.10', '255.255.255.192', '192.0.2.1')
$bench.Observe($first, '198.51.100.11', 'arp')
$bench.Observe($second, '192.0.2.20', 'arp')
$bench.Observe($second, '192.0.2.21', 'ip')
$bench.Observe($second, '192.0.2.20', 'arp')
[int]$version = -1
$before = $bench.SnapshotIfChanged([ref]$version)
Assert-Result ($before[0].PrimaryIp -eq '192.0.2.10') 'Wait while old address is active'
Start-Sleep -Milliseconds 10300
$after = $bench.SnapshotIfChanged([ref]$version)
Assert-Result ($after[0].PrimaryIp -eq '198.51.100.11' -and $after[0].OtherIps[0] -eq '192.0.2.10') 'One packet and ten quiet seconds'
Assert-Result (!$after[0].Mask -and !$after[0].Gateway) 'Old network settings cleared'
Assert-Result ($after[1].PrimaryIp -eq '192.0.2.20') 'Active original IP cancels a pending change'
Assert-Result ($table.Snapshot()[3].PrimaryIp -eq '198.51.100.81') 'Late traffic cannot undo an announcement'
$analyzer::Frame($forwarded, $switch, $null)
$device = $switch.Snapshot()[0]
Assert-Result ($device.PrimaryIp -eq '192.0.2.1' -and !$device.OtherIps.Count) 'Quiet router keeps its address'

$switch.Observe($first, '192.0.2.1', 'probe')
$devices = $switch.Snapshot()
Assert-Result (!$devices[0].SameIpAs.Count -and !$devices[1].PrimaryIp -and $devices[1].Looking.ContainsKey('192.0.2.1')) 'A probe is only a question'
$switch.Observe($first, '192.0.2.1', 'announce')
Assert-Result ($switch.Snapshot()[0].SameIpAs[0] -eq $first) 'Two owners trigger Duplicate IP'
$switch.NetInfo($first, '192.0.2.10', '255.255.255.192', '192.0.2.62')
Assert-Result (!$switch.Snapshot()[0].SameIpAs.Count -and $switch.AllKnownIps().Contains('192.0.2.62')) 'Conflict cleared and gateway reserved'
$switch.NetInfo($first, '192.0.2.10', '255.255.255.192', '0.0.0.0')
Assert-Result (!$switch.Snapshot()[1].Gateway) 'Device cleared its gateway'

# Enumerate choices only. PickIp would make real ARP requests.
[string[]]$busy = 9..14 | ForEach-Object { "192.0.2.$_" }
$available = @($net::LaptopAddresses('192.0.2.10', '255.255.255.192', $busy))
Assert-Result ($available.Count -eq 56 -and '192.0.2.15' -in $available -and '192.0.2.63' -notin $available) 'Busy /26 still has free addresses'
$available = @($net::LaptopAddresses('192.0.2.9', '255.255.255.252', [string[]]@()))
Assert-Result ($available.Count -eq 1 -and $available[0] -eq '192.0.2.10') 'Only the other host is eligible on a /30'

# Exercise the grid without opening a window. Simulate a tick before the MAC is known.
$list = New-TestTable
$list.ObserveIpOnly('192.0.2.64', 'onvif', $null)
$list.Observe($router, '192.0.2.1', 'arp')
$grid = [Activator]::CreateInstance($app.GetType('IPFinder.DeviceGrid'))
try {
    $toggle = $grid.GetType().GetMethod('ToggleTick', [Reflection.BindingFlags]'Instance,NonPublic')
    $grid.RefreshRows($list.Snapshot(), '')
    $toggle.Invoke($grid, @($grid.Selected))
    $list.Observe($first, '192.0.2.64', 'arp')
    $list.Observe($second, '192.0.2.64', 'arp')
    $list.Name($second, "Workshop" + [char]9 + "Entrance" + [char]13 + [char]10 + "Camera")
    $devices = $list.Snapshot()
    $grid.RefreshRows($devices, '')
    Assert-Result ($grid.NeedsRetick -and !$grid.ExportDevices().Count) 'Ambiguous tick blocks Export all'
    $toggle.Invoke($grid, @($devices[2]))
    $grid.RefreshRows($devices, '192.0.2.1')
    $picked = $grid.ExportDevices()
    Assert-Result ($picked.Count -eq 1 -and $picked[0].Mac -eq $second) 'Reticked device survives filtering'

    $form = $app.GetType('IPFinder.MainForm')
    $rows = $form.GetMethod('ExportRows', [Reflection.BindingFlags]'Static,NonPublic').Invoke($null, (,$picked))
    Assert-Result ($rows.Count -eq 2 -and $rows[1].Length -eq 8 -and $rows[1][3] -eq 'Workshop Entrance Camera') 'One clean model field for all formats'
}
finally { $grid.Dispose() }
