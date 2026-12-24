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
# The old address can also be a normal IP when the camera falls back to link-local.
$fallback = New-TestTable
$fallback.Observe($first, '192.0.2.50', 'arp')
$fallback.Observe($first, '169.254.22.7', 'announce')
foreach ($method in 'arpreply', 'arp', 'ip', 'onvif') {
    $fallback.Observe($first, '192.0.2.50', $method)
    Assert-Result ($fallback.Snapshot()[0].PrimaryIp -eq '169.254.22.7') "Link-local announcement survives late $method"
}
$fallback.Observe($second, '192.0.2.51', 'arpscan')
$fallback.Observe($second, '169.254.22.8', 'ip')
Assert-Result ($fallback.Snapshot()[1].PrimaryIp -eq '192.0.2.51') 'Link-local alias leaves the factory address in place'
# A camera with both kinds of address often answers ONVIF from the link-local one and lists both.
$both = New-TestTable
$both.Observe($first, '169.254.22.7', 'ip')
$both.Observe($first, '169.254.22.7', 'onvif')
$both.Observe($first, '192.0.2.45', 'onvif')
$both.Observe($first, '169.254.22.7', 'ip')
$camera = $both.Snapshot()[0]
Assert-Result ($camera.PrimaryIp -eq '192.0.2.45' -and $camera.OtherIps[0] -eq '169.254.22.7') 'A listed normal IP is preferred over link-local'
# Late ARP from the previous address after an announcement should not flip it back after 10 quiet seconds.
$table.Observe($devices[3].Mac, '198.51.100.80', 'arp')
# A router that answers ARP for everything (proxy ARP) keeps only the address it really uses.
$proxy = New-TestTable
$proxy.Observe($router, '192.0.2.1', 'arp')
$proxy.Observe($second, '198.51.100.7', 'arpscan')
1..30 | ForEach-Object { $proxy.Observe($router, "198.51.100.$_", 'arpscan') }
$proxyFirst = New-TestTable
1..30 | ForEach-Object { $proxyFirst.Observe($router, "198.51.100.$_", 'arpreply') }
$proxyFirst.Observe($router, '192.0.2.1', 'ip')
# A router can answer for just one camera, either before or after its own traffic.
$singleProxy = New-TestTable
$singleProxy.Observe($router, '192.0.2.1', 'arp')
$singleProxy.Observe($router, '198.51.100.64', 'arpreply')
$singleProxy.Observe($first, '198.51.100.64', 'announce')
$earlyProxy = New-TestTable
$earlyProxy.Observe($router, '198.51.100.64', 'arpscan')
$earlyProxy.Observe($router, '192.0.2.1', 'ip')
$twoReplies = New-TestTable
$twoReplies.Observe($router, '198.51.100.64', 'arpscan')
$twoReplies.Observe($router, '198.51.100.65', 'arpreply')
Assert-Result (!$twoReplies.Snapshot().Count -and !$twoReplies.AllKnownIps().Count) 'Two conflicting ARP replies alone prove neither address'
$twoReplies.Observe($router, '192.0.2.1', 'announce')

# Without packet capture, repeat ONVIF replies should still follow a camera by MAC.
$link = [Activator]::CreateInstance($app.GetType('IPFinder.AdapterInfo'))
$link.Addrs.Add([Collections.Generic.KeyValuePair[string,string]]::new('192.0.2.50', '255.255.255.0'))
$link.Gateways.Add('192.0.2.1')
# Ethernet may get DHCP or a temporary IP during a scan. Only the open
# socket's current address can be used to classify its replies.
$startLink = [Activator]::CreateInstance($app.GetType('IPFinder.AdapterInfo'))
$startLink.Id = $link.Id = 'ethernet'
$startLink.Up = $link.Up = $true
$startLink.Addrs.Add([Collections.Generic.KeyValuePair[string,string]]::new('169.254.22.10','255.255.0.0'))
$replyLink = $startLink.ReplyLink($link, '192.0.2.50')
Assert-Result ($replyLink -eq $link -and $replyLink.Gateways.Contains('192.0.2.1')) 'Discovery uses the new Ethernet subnet and gateway after DHCP or Connect'
Assert-Result (!$startLink.ReplyLink($link, '169.254.22.10') -and !$startLink.ReplyLink($null, '192.0.2.50')) 'Ignore replies from the old binding or a missing adapter'
$startLink.Wifi = $true
Assert-Result (!$startLink.ReplyLink($link, '192.0.2.50')) 'A changed Wi-Fi link cannot refresh an old scan'
$names = [Collections.Generic.List[string]]::new()
$names.Add('Test camera')
$id = $analyzer::ReplyIdentity('<w:MessageID>uuid:random</w:MessageID><w:Address>urn:uuid:cam-a</w:Address>', 'onvif', $names)
$id2 = $analyzer::ReplyIdentity("USN: uuid:cam-b::upnp:rootdevice", 'ssdp', $names)
Assert-Result ($id -eq 'uuid:cam-a' -and $id2 -eq 'uuid:cam-b') 'Match device IDs, not discovery message IDs'
# The camera can answer before the router reveals its own address. Even repeat
# replies from one IP don't prove the MAC belongs to the camera.
$socketProxy = New-TestTable
foreach ($repeat in 1..2) {
    $socketProxy.DiscoveryReply($link, $router, '192.0.2.64', 'onvif', $names, $null, $id)
}
$socketProxy.DiscoveryReply($link, $router, '192.0.2.64', 'ssdp', $names, 'http://192.0.2.64/info', $id2)
$socketProxy.Observe($router, '192.0.2.65', 'arpscan')
Assert-Result (!$socketProxy.StillAt($router, '192.0.2.64')) 'Another ARP answer invalidates the tentative camera MAC'
$socketProxy.Observe($router, '192.0.2.1', 'announce')
$socketRows = $socketProxy.Snapshot()
$routerRow = $socketRows | Where-Object Mac -eq $router
$cameraRow = $socketRows | Where-Object PrimaryIp -eq '192.0.2.64'
Assert-Result ($socketRows.Count -eq 2 -and $routerRow.PrimaryIp -eq '192.0.2.1' -and !$routerRow.OtherIps.Count -and !$routerRow.Names.Count -and !$routerRow.Location) 'A late gateway announcement leaves no camera details on the router'
Assert-Result (!$cameraRow.Mac -and $cameraRow.Names.Contains('Test camera') -and $cameraRow.Methods.Contains('ssdp')) 'Keep the camera by IP until its own MAC is known'
$socketProxy.Observe($first, '192.0.2.64', 'announce')
$cameraRow = $socketProxy.Snapshot() | Where-Object Mac -eq $first
Assert-Result ($socketProxy.Snapshot().Count -eq 2 -and $cameraRow.Names.Contains('Test camera') -and $cameraRow.Location -eq 'http://192.0.2.64/info') 'The real camera inherits its discovery details'
$secondary = New-TestTable
$secondary.DiscoveryReply($link, $router, '192.0.2.64', 'onvif', $names, $null, $id)
$secondary.Observe($router, '192.0.2.2', 'arp')
$otherRouter = $secondary.Snapshot() | Where-Object Mac -eq $router
Assert-Result ($otherRouter.PrimaryIp -eq '192.0.2.2' -and !$otherRouter.OtherIps.Count -and !$otherRouter.Names.Count) 'A secondary router can identify itself without being the default gateway'
$arpBeforeMove = New-TestTable
$arpBeforeMove.DiscoveryReply($link, $first, '192.0.2.64', 'onvif', $names, $null, $id)
$arpBeforeMove.Observe($first, '192.0.2.65', 'arpreply')
$arpBeforeMove.DiscoveryReply($link, $first, '192.0.2.65', 'onvif', $names, $null, $id)
Assert-Result ($arpBeforeMove.Snapshot().Count -eq 1 -and $arpBeforeMove.StillAt($first, '192.0.2.64')) 'An ARP reply before the matching camera ID still waits for the quiet period'
$move = New-TestTable
$move.Observe($first, '192.0.2.64', 'arpscan')
$move.DiscoveryReply($replyLink, $first, '192.0.2.64', 'onvif', $names, $null, $id)
$move.DiscoveryReply($replyLink, $first, '192.0.2.64', 'ssdp', $names, $null, $id2)
$move.DiscoveryReply($replyLink, $first, '192.0.2.65', 'onvif', $names, $null, $id)
Assert-Result ($move.Snapshot().Count -eq 1 -and $move.Snapshot()[0].PrimaryIp -eq '192.0.2.64') 'A UPnP reply cannot overwrite the ONVIF ID while following a move'
$legacy = New-TestTable
$scope = $analyzer::ReplyIdentity('<ProbeMatch/>', 'onvif', $names)
foreach ($extraIp in @($false, $true)) {
    # A shared model name is weak evidence after conflicting ARP. Even a
    # matching UUID cannot excuse a MAC answering for a third address.
    $proxyId = if ($extraIp) { $id } else { $scope }
    $crowded = New-TestTable
    $crowded.DiscoveryReply($link, $router, '192.0.2.64', 'onvif', $names, $null, $proxyId)
    $crowded.Observe($router, '192.0.2.65', 'arpreply')
    if ($extraIp) { $crowded.Observe($router, '192.0.2.1', 'arpscan') }
    $crowded.DiscoveryReply($link, $router, '192.0.2.65', 'onvif', $names, $null, $proxyId)
    $separate = $crowded.Snapshot()
    Assert-Result ($separate.Count -eq 2 -and !$separate[0].Mac -and !$separate[1].Mac -and
        $separate.PrimaryIp -contains '192.0.2.64' -and $separate.PrimaryIp -contains '192.0.2.65') "Conflicting proxy replies keep both cameras separate (third address $extraIp)"
}
$legacy.Observe($first, '192.0.2.64', 'arpscan')
$legacy.DiscoveryReply($link, $first, '192.0.2.64', 'onvif', $names, $null, $scope)
$legacy.DiscoveryReply($link, $first, '192.0.2.65', 'onvif', $names, $null, $scope)
$shared = New-TestTable
$shared.DiscoveryReply($link, $router, '192.0.2.1', 'onvif', $names, $null, $id)
$shared.DiscoveryReply($link, $router, '192.0.2.12', 'onvif', $names, $null, $id)
$shared.DiscoveryReply($link, $second, '192.0.2.20', 'onvif', $names, $null, $id)
$shared.DiscoveryReply($link, $second, '192.0.2.21', 'onvif', $names, $null, $id2)
Assert-Result ($shared.Snapshot().Count -eq 4 -and $shared.Snapshot()[0].PrimaryIp -eq '192.0.2.1' -and !$shared.Snapshot()[0].OtherIps.Count -and !$shared.Snapshot()[2].OtherIps.Count) 'A gateway or different device ID never proves a move'
# The scan stops just after a packet from a camera's second address.
$stopped = New-TestTable
$stopped.Observe($first, '192.0.2.10', 'arp')
$stopped.Observe($first, '192.0.2.11', 'ip')
$stopped.Listening = $false
[int]$version = -1
$before = $bench.SnapshotIfChanged([ref]$version)
Assert-Result ($before[0].PrimaryIp -eq '192.0.2.10') 'Wait while old address is active'
Start-Sleep -Milliseconds 10300
$moved = $move.Snapshot()
Assert-Result ($arpBeforeMove.Snapshot().Count -eq 1 -and $arpBeforeMove.StillAt($first, '192.0.2.65')) 'The camera follows its matching ID even when ARP arrives first'
Assert-Result ($legacy.Snapshot().Count -eq 1 -and $legacy.Snapshot()[0].PrimaryIp -eq '192.0.2.65') 'Matching MAC and ONVIF scopes follow a local camera without a UUID'
Assert-Result ($moved.Count -eq 1 -and $moved[0].Mac -eq $first -and $moved[0].PrimaryIp -eq '192.0.2.65' -and $moved[0].OtherIps[0] -eq '192.0.2.64') 'Socket replies follow a camera after ten quiet seconds without packet capture'
$after = $bench.SnapshotIfChanged([ref]$version)
Assert-Result ($after[0].PrimaryIp -eq '198.51.100.11' -and $after[0].OtherIps[0] -eq '192.0.2.10') 'One packet and ten quiet seconds'
Assert-Result (!$after[0].Mask -and !$after[0].Gateway) 'Old network settings cleared'
Assert-Result ($after[1].PrimaryIp -eq '192.0.2.20') 'Active original IP cancels a pending change'
Assert-Result ($table.Snapshot()[3].PrimaryIp -eq '198.51.100.81') 'Late traffic and ARP cannot undo an announcement'
Assert-Result ($fallback.Snapshot()[0].PrimaryIp -eq '169.254.22.7') 'Late packets cannot switch back after ten seconds'
$fallback.Observe($first, '192.0.2.50', 'ip')
Assert-Result ($fallback.Snapshot()[0].PrimaryIp -eq '192.0.2.50') 'Fresh traffic after the quiet period can return to the normal address'
$analyzer::Frame($forwarded, $switch, $null)
$device = $switch.Snapshot()[0]
Assert-Result ($device.PrimaryIp -eq '192.0.2.1' -and !$device.OtherIps.Count) 'Quiet router keeps its address'

Assert-Result ($stopped.Snapshot()[0].PrimaryIp -eq '192.0.2.10') 'Main IP stays put after the scan stops'
foreach ($t in $proxy, $proxyFirst, $singleProxy, $earlyProxy, $twoReplies) {
    $device = $t.Snapshot() | Where-Object { $_.Mac -eq $router }
    Assert-Result ($device.PrimaryIp -eq '192.0.2.1' -and !$device.OtherIps.Count) 'Proxy ARP answers do not become router addresses'
}
Assert-Result (!$singleProxy.Snapshot()[1].SameIpAs.Count) 'One proxy ARP reply does not create a duplicate camera IP'
$device = $proxy.Snapshot() | Where-Object { $_.Mac -eq $second }
Assert-Result ($device.PrimaryIp -eq '198.51.100.7') 'A device that answers for one address is still found'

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
# Use simulated SendARP results only. A Windows error cannot approve a temporary IP.
Assert-Result ($net::CandidateAvailable($null, 67) -and !$net::CandidateAvailable($first, 0)) 'An unanswered address can be considered, an occupied one is skipped'
foreach ($code in 87, 1168, -1, 0) {
    $stoppedOnError = $false
    try { $null = $net::CandidateAvailable($null, $code) }
    catch { $stoppedOnError = $_.Exception.GetBaseException().Message.Contains('ARP') }
    Assert-Result $stoppedOnError "An inconclusive ARP result ($code) stops Connect"
}

# Exercise the grid without opening a window. Simulate a tick before the MAC is known.
$list = New-TestTable
$list.ObserveIpOnly('192.0.2.64', 'onvif', $null)
$list.Observe($router, '192.0.2.1', 'arp')
$grid = [Activator]::CreateInstance($app.GetType('IPFinder.DeviceGrid'))
try {
    $toggle = $grid.GetType().GetMethod('ToggleTick', [Reflection.BindingFlags]'Instance,NonPublic')
    $grid.RefreshRows($list.Snapshot(), '')
    $columns = $grid.Columns | Sort-Object DisplayIndex | ForEach-Object { $_.HeaderText }
    Assert-Result (($columns -join '|') -eq '|IP address|Manufacturer|Model|MAC address|Status') 'IP is the first column after the checkbox'
    Assert-Result ($grid.Rows[0].Cells[1].Value -eq '192.0.2.64' -and $grid.Selected.PrimaryIp -eq '192.0.2.64') 'First device remains selected after column reorder'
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

    # The second MAC might arrive in a later refresh, while its row is hidden by a search.
    $later = New-TestTable
    $grid.RefreshRows($later.Snapshot(), '')
    $later.ObserveIpOnly('192.0.2.64', 'onvif', $null)
    $grid.RefreshRows($later.Snapshot(), '')
    $toggle.Invoke($grid, @($grid.Selected))
    $later.Observe($first, '192.0.2.64', 'arp')
    $grid.RefreshRows($later.Snapshot(), '')
    Assert-Result (!$grid.NeedsRetick -and $grid.ExportDevices()[0].Mac -eq $first) 'Tick follows a unique MAC'
    $later.Observe($second, '192.0.2.64', 'arp')
    $grid.RefreshRows($later.Snapshot(), $first)
    Assert-Result ($grid.NeedsRetick -and !$grid.TickCount -and !$grid.ExportDevices().Count) 'A later duplicate blocks export even when filtered out'
    $toggle.Invoke($grid, @($grid.Selected))
    $grid.RefreshRows($later.Snapshot(), '')
    Assert-Result (!$grid.NeedsRetick -and $grid.ExportDevices()[0].Mac -eq $first) 'A deliberate MAC tick survives the same duplicate'
    $later.Observe($router, '192.0.2.9', 'arp')
    $grid.RefreshRows($later.Snapshot(), '')
    $grid.GetType().GetMethod('SortOn', [Reflection.BindingFlags]'Instance,NonPublic').Invoke($grid, @(1))
    Assert-Result ($grid.Rows[0].Cells[1].Value -eq '192.0.2.9' -and $grid.Selected.Mac -eq $first -and $grid.ExportDevices()[0].Mac -eq $first) 'IP sort keeps the selected device and its tick'
    $grid.RefreshRows((New-TestTable).Snapshot(), '')
    Assert-Result (!$grid.NeedsRetick -and !$grid.TickCount) 'A new scan clears tick history'

    # A wheel notch over the scrollbar must move the same number of rows in both directions.
    $many = New-TestTable
    1..100 | ForEach-Object { $many.Observe(('02:00:00:00:01:{0:X2}' -f $_), "192.0.2.$_", 'arpscan') }
    $null = $grid.Handle
    $grid.RefreshRows($many.Snapshot(), '')
    $strip = $grid.Controls | Where-Object { $_.GetType().Name -eq 'ScrollStrip' }
    $methods = [Reflection.BindingFlags]'Instance,NonPublic'
    $wheel = $strip.GetType().GetMethod('OnMouseWheel', $methods)
    foreach ($size in @([Drawing.Size]::new(422,211), [Drawing.Size]::new(790,451))) {
        $grid.Size = $size
        $grid.FirstDisplayedScrollingRowIndex = 0
        $strip.GetType().GetMethod('FollowTarget', $methods).Invoke($strip, @($null, [EventArgs]::Empty))
        $wheel.Invoke($strip, @([Windows.Forms.MouseEventArgs]::new('None',0,8,75,-120)))
        $down = $grid.FirstDisplayedScrollingRowIndex
        $wheel.Invoke($strip, @([Windows.Forms.MouseEventArgs]::new('None',0,8,75,120)))
        Assert-Result (($down -gt 0 -or [Windows.Forms.SystemInformation]::MouseWheelScrollLines -eq 0) -and $grid.FirstDisplayedScrollingRowIndex -eq 0) "Scrollbar wheel returns to the same row at $size"

        # Drag one pixel at a time in both directions, including back to the start.
        $grid.FirstDisplayedScrollingRowIndex = 25
        $strip.GetType().GetMethod('FollowTarget', $methods).Invoke($strip, @($null, [EventArgs]::Empty))
        $thumb = $strip.GetType().GetMethod('Thumb', $methods).Invoke($strip, $null)
        $y = $thumb.Top + 5
        $strip.GetType().GetMethod('OnMouseDown', $methods).Invoke($strip, @([Windows.Forms.MouseEventArgs]::new('Left',1,8,$y,0)))
        $drag = $strip.GetType().GetMethod('OnMouseMove', $methods)
        $positions = @{}
        foreach ($delta in 1,2,3,4,5,0,-1,-2,-3,-4,-5,0) {
            $drag.Invoke($strip, @([Windows.Forms.MouseEventArgs]::new('Left',0,8,($y+$delta),0)))
            $offset = $grid.FirstDisplayedScrollingRowIndex - 25
            if ($delta -gt 0) { $positions[$delta] = $offset }
            elseif ($delta -eq 0) { Assert-Result ($offset -eq 0) "Dragging back leaves no row drift at $size" }
            else { Assert-Result ($offset -eq -$positions[(-$delta)]) "Drag moves equal rows at $delta pixels at $size" }
        }
        Assert-Result ($positions[5] -gt 0) "Dragging moves the list at $size"
        $drag.Invoke($strip, @([Windows.Forms.MouseEventArgs]::new('Left',0,8,($strip.Height+10),0)))
        Assert-Result ($grid.Rows[99].Displayed -and $grid.GetRowDisplayRectangle(99,$false).Bottom -le $grid.Height) "Dragging to the end shows the complete last row at $size"
        $drag.Invoke($strip, @([Windows.Forms.MouseEventArgs]::new('Left',0,8,0,0)))
        Assert-Result ($grid.FirstDisplayedScrollingRowIndex -eq 0) "Dragging to the top shows the first row at $size"
        $strip.GetType().GetMethod('OnMouseCaptureChanged', $methods).Invoke($strip, @([EventArgs]::Empty))
    }
}
finally { $grid.Dispose() }

# Link-local fallback: announced fallback moves to 169.254.x.x, while unannounced alias traffic does not.
$ll = New-TestTable
$ll.Observe($first, '192.0.2.50', 'arp')
$ll.Observe($first, '169.254.22.7', 'announce')
$ll.Observe($second, '192.0.2.51', 'arp')
$ll.Observe($second, '169.254.22.8', 'ip')
$llDevices = $ll.Snapshot()
Assert-Result ($llDevices[0].PrimaryIp -eq '169.254.22.7') 'Link-local announcement is followed'
Assert-Result ($llDevices[1].PrimaryIp -eq '192.0.2.51') 'Dual-homed link-local alias does not override normal IP'
$ll.Observe($first, '192.0.2.50', 'announce')
Assert-Result ($ll.Snapshot()[0].PrimaryIp -eq '192.0.2.50') 'A fresh announcement can move straight back to the old IP'

# Forwarded Hikvision SADP multicast naming another MAC must not overwrite the router entry.
$sadpXml = [Text.Encoding]::UTF8.GetBytes('<ProbeMatch><IPv4Address>198.51.100.99</IPv4Address><IPv4SubnetMask>255.255.255.0</IPv4SubnetMask><IPv4Gateway>198.51.100.1</IPv4Gateway><MAC>02-00-00-00-00-11</MAC></ProbeMatch>')
$udpLen = 8 + $sadpXml.Length
$ipLen = 20 + $udpLen
[byte[]]$sadpHdr = 1,0,94,127,255,250, 2,0,0,0,0,51, 8,0,
                   69,0,([byte]($ipLen -shr 8)),([byte]($ipLen -band 255)),0,0,0,0,16,17,0,0,
                   198,51,100,99, 239,255,255,250,
                   ([byte](37020 -shr 8)),([byte](37020 -band 255)),([byte](37020 -shr 8)),([byte](37020 -band 255)),
                   ([byte]($udpLen -shr 8)),([byte]($udpLen -band 255)),0,0
[byte[]]$sadpFrame = $sadpHdr + $sadpXml
$analyzer::Frame($sadpFrame, $switch, $null)
$rtr = $switch.Snapshot()[0]
Assert-Result ($rtr.PrimaryIp -eq '192.0.2.1' -and !$rtr.Mask -and !$rtr.Gateway) 'Forwarded vendor multicast ignored on router'

# A device can send any text as its IP. Only plain addresses are accepted, because Connect puts them in a command.
$valid = $app.GetType('IPFinder.U')
Assert-Result ($valid::IsUsableHostIp('192.168.1.64')) 'Plain IP accepted'
foreach ($bad in '192.168.1.64.evil.example', '192.168.1.64." "\\server\share', '300.1.1.1', ' 192.168.1.64', '192.168.1') {
    Assert-Result (!$valid::IsUsableHostIp($bad)) "Rejected as an IP: $bad"
}

# A device using the same IP as the laptop (often its Wi-Fi) must be shown as a conflict, not hidden.
$own = New-TestTable
$own.SetOwn([string[]]@('02:00:00:00:00:02'), [string[]]@('192.0.2.108'))
$own.Observe($first, '192.0.2.108', 'announce')
$own.Observe('02:00:00:00:00:02', '192.0.2.108', 'arp')
$clash = $own.Snapshot()
Assert-Result ($clash.Count -eq 1 -and $clash[0].UsesLaptopIp -and $clash[0].SameIpAs[0] -eq 'this laptop') 'Device sharing the laptop IP is shown'
$own.SetOwn([string[]]@('02:00:00:00:00:02'), [string[]]@())
$clash = $own.Snapshot()
Assert-Result (!$clash[0].UsesLaptopIp -and !$clash[0].SameIpAs.Count) 'Conflict clears when the laptop gives up the IP'
$ipOnly = New-TestTable
$ipOnly.ObserveIpOnly('192.0.2.108', 'onvif', $null)
$ipOnly.AddOwnIp('192.0.2.108')
$row = $ipOnly.Snapshot()[0]
Assert-Result (!$row.Mac -and $row.UsesLaptopIp -and $row.SameIpAs[0] -eq 'this laptop') 'A new laptop IP conflict blocks Connect before the MAC is known'
$ipOnly.SetOwn([string[]]@('02:00:00:00:00:02'), [string[]]@())
Assert-Result (!$ipOnly.Snapshot()[0].UsesLaptopIp) 'An IP-only device can be selected for Connect after the conflict clears'
$pendingIp = $ipOnly.Snapshot()[0]
Assert-Result ($ipOnly.StillAt($pendingIp.Key, $pendingIp.PrimaryIp)) 'Connect can recheck a device by its IP-only row key'
$ipOnly.AddOwnIp('192.0.2.108')
Assert-Result (!$ipOnly.StillAt($pendingIp.Key, $pendingIp.PrimaryIp)) 'A pending IP-only connection is cancelled if the laptop takes the address'
$ipOnly.Clear()
$ipOnly.SetOwn([string[]]@(), [string[]]@())
Assert-Result (!$ipOnly.StillAt($pendingIp.Key, $pendingIp.PrimaryIp)) 'A cleared IP-only row cannot be opened'

# Connect reuses an existing link-local address when talking to a link-local device.
$adapter = [Activator]::CreateInstance($app.GetType('IPFinder.AdapterInfo'))
$adapter.Mac = '00:E0:4C:68:01:02'
$adapter.Description = 'Realtek USB GbE'
$adapter.Addrs.Add([Collections.Generic.KeyValuePair[string,string]]::new('169.254.83.17', '255.255.0.0'))
Assert-Result ($net::AlreadyReachable('169.254.22.7', $null, $adapter)) 'Link-local device reuses laptop link-local IP'
Assert-Result (!$net::AlreadyReachable('192.0.2.10', $null, $adapter)) 'Normal device still needs temporary IP'

# Ask the Windows routing table about loopback only. This sends no traffic.
$route = $app.GetType('IPFinder.Routes')
$loopback = [Net.NetworkInformation.NetworkInterface]::LoopbackInterfaceIndex
Assert-Result ($route::UsesAdapter('127.0.0.1', $loopback) -and !$route::UsesAdapter('127.0.0.1', ($loopback + 1))) 'Wrong outgoing interface rejected'
Assert-Result ($move.StillAt($first, '192.0.2.65') -and !$move.StillAt($first, '192.0.2.64')) 'A pending connection cannot use the previous camera IP'

# A Wi-Fi scan asks every address on the laptop's own network, capped at 1,022.
function Get-Hosts([string]$ip, [string]$mask) {
    $a = [Activator]::CreateInstance($app.GetType('IPFinder.AdapterInfo'))
    if ($ip) { $a.Addrs.Add([Collections.Generic.KeyValuePair[string,string]]::new($ip, $mask)) }
    return $a.NetworkHosts()
}
$hosts = @(Get-Hosts '192.0.2.77' '255.255.255.0')
Assert-Result ($hosts.Count -eq 254 -and $hosts[0] -eq '192.0.2.1' -and $hosts[253] -eq '192.0.2.254') 'Wi-Fi scan covers the whole network'
$hosts = @(Get-Hosts '10.20.30.45' '255.255.0.0')
Assert-Result ($hosts.Count -eq 1022 -and $hosts[0] -eq '10.20.28.1' -and $hosts[1021] -eq '10.20.31.254') 'A large Wi-Fi network is cut down around the laptop'
Assert-Result (@(Get-Hosts '192.0.2.77' '255.255.255.255').Count -eq 0 -and @(Get-Hosts $null $null).Count -eq 0) 'No Wi-Fi addresses to scan without a network'

# Hyper-V can take over the Wi-Fi card. Uses the adapter list from a real laptop where that happened.
$info = $app.GetType('IPFinder.AdapterInfo')
$wlan = $app.GetType('IPFinder.WifiCards')
# The radio at 7 connects through a bridge at 11 to virtual adapter 3. Wired adapter 4 is unrelated.
$above = $wlan::Above(7, [int[][]]@(@(3,11), @(4,8), @(11,7), @(11,3), @(0,7), @(12,0)))
Assert-Result ($above.Count -eq 2 -and $above.Contains(3) -and $above.Contains(11)) 'Follow only the radio through the Windows interface stack, ignoring cycles and zero indices'
$radios = [Collections.Generic.Dictionary[int,string]]::new()
foreach ($index in $above) { $radios.Add($index, 'test-radio') }
$noRadios = [Collections.Generic.Dictionary[int,string]]::new()
$laptop = @(
    @('Ethernet', 'Intel(R) Ethernet Connection (4) I219-LM', 'Ethernet', $false, $false, 'real'),
    @('Ethernet 4', 'Lenovo USB Ethernet', 'Ethernet', $false, $false, 'real'),
    @('vEthernet (Private Switch)', 'Hyper-V Virtual Ethernet Adapter #2', 'Ethernet', $true, $false, ''),
    @('Ethernet 3', 'VirtualBox Host-Only Ethernet Adapter', 'Ethernet', $true, $false, ''),
    @('vEthernet (External Virtual Switch)', 'Hyper-V Virtual Ethernet Adapter #3', 'Ethernet', $true, $true, 'wifi'),
    @('vEthernet (Isolated cameras)', 'Hyper-V Virtual Ethernet Adapter #3', 'Ethernet', $true, $false, 'wifi'),
    @('vEthernet (Shared Ethernet)', 'Hyper-V Virtual Ethernet Adapter #4', 'Ethernet', $true, $true, ''),
    @('Local Area Connection* 1', 'Microsoft Wi-Fi Direct Virtual Adapter', 'Wireless80211', $false, $false, ''),
    @('vEthernet (Default Switch)', 'Hyper-V Virtual Ethernet Adapter', 'Ethernet', $true, $false, ''),
    @('Wi-Fi', 'Intel(R) Wireless-AC 9560 160MHz', 'Wireless80211', $true, $true, 'real'))
foreach ($row in $laptop) {
    $a = [Activator]::CreateInstance($info)
    $a.Name = $row[0]; $a.Description = $row[1]; $a.Up = $row[3]
    if ($a.Description -match '#(\d+)$') { $a.Index = [int]$Matches[1] }
    $a.Addrs.Add([Collections.Generic.KeyValuePair[string,string]]::new('192.0.2.50','255.255.255.0'))
    if ($row[4]) { $a.Gateways.Add('192.0.2.1') }
    $kind = if ($info::CarriesWifi($a, $radios)) { 'wifi' } elseif ($info::IsRealCard($a, [Net.NetworkInformation.NetworkInterfaceType]$row[2])) { 'real' } else { '' }
    Assert-Result ($kind -eq $row[5]) "Adapter list: $($row[0]) is '$kind'"
    Assert-Result (!$info::CarriesWifi($a, $noRadios)) "Without a linked radio, $($row[0]) isn't treated as shared Wi-Fi"
}

# The backup must describe the original settings, and Restore must recognise them.
function New-Adapter([bool]$dhcp, [string[]]$ips, [string[]]$gateways) {
    $a = [Activator]::CreateInstance($app.GetType('IPFinder.AdapterInfo'))
    $a.Dhcp = $dhcp
    foreach ($ip in $ips) { $a.Addrs.Add([Collections.Generic.KeyValuePair[string,string]]::new($ip, '255.255.255.0')) }
    foreach ($g in $gateways) { $a.Gateways.Add($g) }
    return $a
}
$static = New-Adapter $false @('192.0.2.10', '192.0.2.11', '169.254.9.9') @('192.0.2.1')
$saved = $net::SettingsLines($static)
Assert-Result (($saved -join ' ') -eq 'dhcp=0 addr=192.0.2.10/255.255.255.0 addr=192.0.2.11/255.255.255.0 addr=169.254.9.9/255.255.255.0 gw=192.0.2.1') 'Backup lists every static setting'
Assert-Result ($net::SameSettings($saved, $static)) 'Unchanged static settings recognised'
Assert-Result (!$net::SameSettings($saved, (New-Adapter $false @('192.0.2.10', '169.254.9.9') @('192.0.2.1')))) 'Missing second address noticed'
Assert-Result (!$net::SameSettings($saved, (New-Adapter $false @('192.0.2.10', '192.0.2.11') @('192.0.2.1')))) 'Missing secondary link-local address noticed'
Assert-Result (!$net::SameSettings($saved, (New-Adapter $false @('192.0.2.10', '192.0.2.11', '169.254.9.9') @()))) 'Missing gateway noticed'
Assert-Result (!$net::SameSettings($saved, (New-Adapter $true @('192.0.2.10', '192.0.2.11') @('192.0.2.1')))) 'Static to DHCP noticed'
$typed = $net::SettingsLines((New-Adapter $false @('169.254.1.5') @()))
Assert-Result ($typed -contains 'addr=169.254.1.5/255.255.255.0') 'A typed-in link-local address is kept'
Assert-Result (($net::SettingsLines((New-Adapter $true @('169.254.1.5') @())) -join ' ') -eq 'dhcp=1') 'Automatic DHCP fallback is not a static setting'
$auto = $net::SettingsLines((New-Adapter $true @('192.0.2.77') @('192.0.2.1')))
Assert-Result ($net::SameSettings($auto, (New-Adapter $true @() @()))) 'DHCP counts as original while waiting for an address'
Assert-Result (!$net::SameSettings($auto, (New-Adapter $false @('192.0.2.77') @('192.0.2.1')))) 'DHCP to static noticed'

# Failed Connect can discard a new backup only after a definite refusal and a matching readback.
$static.Id = 'test-adapter'
$static.Index = 7
Assert-Result ($net::ConfirmedUnchanged(1, $static, $static)) 'Unchanged adapter after a definite refusal'
Assert-Result (!$net::ConfirmedUnchanged(-1, $static, $static)) 'Keep backup after a timeout'
Assert-Result (!$net::ConfirmedUnchanged(-2, $static, $static)) 'Keep backup after a command error'
Assert-Result (!$net::ConfirmedUnchanged(1, $static, $null)) 'Keep backup if the adapter disappeared'
$partial = New-Adapter $false @('192.0.2.10') @('192.0.2.1')
$partial.Id = $static.Id
$partial.Index = $static.Index
Assert-Result (!$net::ConfirmedUnchanged(1, $static, $partial)) 'Keep backup after a partial address change'

# Simulate a route failure after Apply. Check what is safe to undo without running netsh.
$temporary = New-Adapter $false @('198.51.100.65') @()
$temporary.Id = $static.Id
$temporary.Index = $static.Index
$changeType = $app.GetType('IPFinder.NetConfig+AddressChange')
$change = [Activator]::CreateInstance($changeType, [object[]]@($static, '198.51.100.65', '255.255.255.0', 'test-backup'))
Assert-Result ($change.CanUndo($temporary) -and $change.CanUndo($static)) 'Undo accepts our temporary IP or the settings already restored'
Assert-Result (!$change.CanUndo($partial) -and !$change.CanUndo($null)) 'Undo leaves a missing or externally changed adapter alone'
$temporary.Id = 'other-adapter'
Assert-Result (!$change.CanUndo($temporary)) 'An interface index reused on another adapter cannot authorize Undo'
$temporary.Id = $static.Id
$retry = [Activator]::CreateInstance($changeType, [object[]]@($temporary, '203.0.113.65', '255.255.255.0', $null))
Assert-Result (!$retry.NewBackup -and $retry.Before.Ipv4 -eq '198.51.100.65') 'A second Connect keeps the earlier working IP and its original backup'
$temporary.Gateways.Add('198.51.100.1')
Assert-Result (!$change.CanUndo($temporary)) 'Undo refuses to overwrite a new gateway'

# Blink needs the hardware ID behind an adapter. Look it up only: never restart anything here.
$power = $app.GetType('IPFinder.AdapterPower')
Assert-Result ($power::InstanceId('{00000000-0000-0000-0000-000000000000}') -eq $null) 'Unknown adapter has no hardware ID'
foreach ($wired in $app.GetType('IPFinder.AdapterInfo')::ListAdapters()) {
    Assert-Result ($power::InstanceId($wired.Id) -match '^[^"]+\\[^"]+$') "Hardware ID found for $($wired.Name)"
}

# Hold fake lookups open. Extra devices should queue up without sending any network requests.
$identify = $app.GetType('IPFinder.Identify')
$privateStatic = [Reflection.BindingFlags]'Static,NonPublic'
$gate = [Threading.ManualResetEventSlim]::new($false)
try {
    $lookup = [Delegate]::CreateDelegate([Action], $gate, $gate.GetType().GetMethod('Wait', [type[]]@()))
    $queue = $identify.GetMethod('Enqueue', $privateStatic)
    1..100 | ForEach-Object { $queue.Invoke($null, @($lookup)) }
    $waiting = $identify.GetField('waiting', $privateStatic).GetValue($null)
    Assert-Result ($identify.GetField('workers', $privateStatic).GetValue($null) -eq 8 -and $waiting.Count -ge 92) 'At most eight model lookups run together'
    # All eight workers are held above. Simulate a hidden adapter blocking a
    # queued request, then disappearing. Discard all work before releasing them.
    $requests = $identify.GetField('asked', $privateStatic).GetValue($null)
    $check = $identify.GetMethod('KeepAttempt', $privateStatic)
    $queuedTable = New-TestTable
    $queuedTable.Observe($first, '192.0.2.64', 'arpscan')
    $queued = $queuedTable.Snapshot()[0]
    $key = "$first 192.0.2.64"
    $identify::Start($queued, $queued.PrimaryIp, $queuedTable, $link)
    $firstTry = $requests[$key]
    Assert-Result ($firstTry -and !$check.Invoke($null, @($key, $firstTry, $false)) -and !$requests.ContainsKey($key)) 'An overlapping adapter leaves a skipped lookup eligible for retry'
    $identify::Start($queued, $queued.PrimaryIp, $queuedTable, $link)
    $nextTry = $requests[$key]
    Assert-Result ($nextTry -and $nextTry -ne $firstTry -and $check.Invoke($null, @($key, $nextTry, $true))) 'The same device can be queued when the overlap clears'
    Assert-Result (!$check.Invoke($null, @($key, $firstTry, $false)) -and $requests[$key] -eq $nextTry) 'An old worker cannot discard a newer lookup'
    $identify::Reset()
    Assert-Result ($waiting.Count -eq 0) 'Stop discards waiting model lookups'
} finally { $identify::Reset(); $gate.Set() }

# A switch's advertised chassis MAC can differ from the Ethernet frame's source.
$switchInfo = $app.GetType('IPFinder.SwitchInfo')
[byte[]]$lldp = 1,128,194,0,0,14, 2,0,0,0,0,1, 136,204, 2,7,4,2,0,0,0,0,3,
               4,3,5,49,50, 6,2,0,120, 14,4,0,4,0,4, 0,0
$unnamed = $switchInfo::Parse($lldp, $null)
$lldp[16] = 7  # Locally assigned chassis ID, not a MAC.
$localId = $switchInfo::Parse($lldp, $null)
[byte[]]$cdp = 1,0,12,204,204,204, 2,0,0,0,0,17, 0,26, 170,170,3,0,0,12,32,0,
              2,180,0,0, 0,1,0,6,83,49, 0,4,0,8,0,0,0,8
$noPort = $switchInfo::Parse($cdp, $null)
Assert-Result ($unnamed.IsBridge -and $unnamed.Details().Contains('Switch MAC address: 02:00:00:00:00:03')) 'LLDP uses the advertised chassis MAC'
Assert-Result (!$localId.Mac -and !$localId.Details().Contains('Switch MAC address')) 'Other LLDP chassis IDs are not MACs'
Assert-Result ($noPort.IsBridge -and !$noPort.Mac -and $noPort.Details().Contains('Frame source MAC: 02:00:00:00:00:11')) 'CDP source is labelled separately'

# Check the status bar, Restore and closing in demo windows. No hardware commands run.
$instance = [Reflection.BindingFlags]'Instance,NonPublic'
$demo = $app.GetType('IPFinder.DemoScanner')
$net::DemoMode = $true
$window = [Activator]::CreateInstance($form, [object[]]@($true))
try {
    $null = $window.Handle
    $local = $form.GetField('laptop', $instance).GetValue($window)
    $network = $form.GetField('network', $instance).GetValue($window)
    $restore = $form.GetField('restore', $instance).GetValue($window)
    foreach ($switchMode in $false, $true) {
        $form.GetMethod('SelectMode', $instance).Invoke($window, @($switchMode))
        $net::AppliedIp = $demo::FakeConnect('192.0.2.88')
        $form.GetMethod('RefreshAdapters', $instance).Invoke($window, $null)
        $form.GetMethod('UpdateAll', $instance).Invoke($window, $null)
        Assert-Result ($network.Text -eq 'Network settings modified' -and $local.Text -eq 'Local IP: 192.0.2.89') 'Show the temporary IP and modified settings'
        $restore.GetType().GetMethod('OnClick', $instance).Invoke($restore, @([EventArgs]::Empty))
        Assert-Result (!$net::Pending -and $network.Text -eq 'Network settings unchanged' -and $local.Text -eq 'Local IP: 169.254.83.17') 'Restore returns to the original demo IP'
    }
    # Wi-Fi is only used when the tech picks it. Connect then works on the Wi-Fi's own range and nowhere else.
    $chosen = $form.GetField('selectedAdapterId', $instance)
    Assert-Result ($chosen.GetValue($window) -eq 'demo') 'Ethernet is chosen automatically, never Wi-Fi'
    $form.GetMethod('SelectMode', $instance).Invoke($window, @($false))
    $chosen.SetValue($window, 'missing-wifi')
    $form.GetMethod('StartScan', $instance).Invoke($window, $null)
    Assert-Result ($chosen.GetValue($window) -eq 'missing-wifi' -and !$form.GetField('scanner', $instance).GetValue($window).Running) 'Losing the selected adapter never starts a scan on another port'
    $form.GetMethod('SelectMode', $instance).Invoke($window, @($true))
    $chosen.SetValue($window, 'demo-wifi')
    $form.GetMethod('UpdateAll', $instance).Invoke($window, $null)
    Assert-Result ($form.GetField('heading', $instance).GetValue($window).Text -eq 'Port Locator needs a cable') 'Port Locator asks for a cable on Wi-Fi'
    Assert-Result (!$form.GetField('find', $instance).GetValue($window).Enabled -and !$form.GetField('blink', $instance).GetValue($window).Enabled) 'Port Locator stays off on Wi-Fi'
    $form.GetMethod('SelectMode', $instance).Invoke($window, @($false))
    $devices = $form.GetField('table', $instance).GetValue($window)
    $deviceGrid = $form.GetField('grid', $instance).GetValue($window)
    $form.GetField('scanAdapterId', $instance).SetValue($window, 'demo-wifi')
    $devices.ObserveIpOnly('192.168.1.64', 'onvif', $null)
    $oldRow = $devices.Snapshot()[0]
    $devices.AddOwnIp('192.168.1.64')
    $form.GetMethod('OnConnect', $instance).Invoke($window, @($oldRow))
    Assert-Result (!$form.GetField('busyConnecting', $instance).GetValue($window)) 'Connect refuses a stale IP-only selection before making changes'
    $devices.SetOwn([string[]]@(), [string[]]@())
    $wifi = $demo::FakeAdapters()[1]
    $devices.Observe($first, '192.168.1.108', 'arpscan')
    Assert-Result ($devices.StillAt($first, '192.168.1.108', $wifi)) 'A queued camera is reachable before it reports a narrower mask'
    $devices.NetInfo($first, '192.168.1.108', '255.255.255.192', $null)
    Assert-Result (!$devices.StillAt($first, '192.168.1.108', $wifi)) 'The latest camera mask blocks pending Wi-Fi work even if the IP stays the same'
    foreach ($case in @('192.168.1.64', $true), @('10.20.30.45', $false)) {
        $devices.Clear()
        $devices.Observe('02:00:00:00:00:21', $case[0], 'announce')
        $deviceGrid.RefreshRows($devices.Snapshot(), '')
        $form.GetMethod('UpdateAll', $instance).Invoke($window, $null)
        Assert-Result ($deviceGrid.Selected.PrimaryIp -eq $case[0] -and $form.GetField('connect', $instance).GetValue($window).Enabled -eq $case[1]) "Wi-Fi Connect for $($case[0]) enabled: $($case[1])"
    }
    # The laptop is .50/24. A camera at .108/26 can't reply directly to .50.
    $devices.Clear()
    $deviceGrid.RefreshRows($devices.Snapshot(), '')
    foreach ($case in @('255.255.255.192', $false), @('invalid', $false), @('255.0.255.0', $false), @('255.255.255.128', $true)) {
        $devices.Clear()
        $devices.NetInfo($first, '192.168.1.108', $case[0], $null)
        $deviceGrid.RefreshRows($devices.Snapshot(), '')
        $reachable = $form.GetMethod('ReachableIp', $instance).Invoke($window, @($deviceGrid.Selected))
        Assert-Result (([bool]$reachable -eq $case[1]) -and ($form.GetField('connect', $instance).GetValue($window).Enabled -eq $case[1])) "Wi-Fi Connect and model lookup respect device mask $($case[0])"
    }
    $ports = $form.GetField('adapters', $instance).GetValue($window)
    $ethernet = $ports[0]
    $ethernet.Addrs.Add([Collections.Generic.KeyValuePair[string,string]]::new('192.168.1.109','255.255.255.0'))
    $form.GetMethod('UpdateAll', $instance).Invoke($window, $null)
    $reachable = $form.GetMethod('ReachableIp', $instance).Invoke($window, @($deviceGrid.Selected))
    Assert-Result (!$reachable -and !$form.GetField('connect', $instance).GetValue($window).Enabled -and $form.GetField('connectHint', $instance).GetValue($window).Text.Contains('Another adapter')) 'An overlapping Ethernet network blocks Wi-Fi Connect and automatic model lookup'
    $ethernet.Addrs.RemoveAt(1)
    $form.GetMethod('UpdateAll', $instance).Invoke($window, $null)
    Assert-Result ($form.GetField('connect', $instance).GetValue($window).Enabled) 'Unrelated Ethernet subnet is safe'
    $active = $form.GetField('activeAdapters', $instance).GetValue($window)
    $hidden = New-Adapter $false @('192.168.1.130') @()
    $hidden.Id = 'test-vpn'
    $hidden.Up = $true
    $active.Add($hidden)
    Assert-Result (!$form.GetMethod('ReachableIp', $instance).Invoke($window, @($deviceGrid.Selected))) 'Hidden adapter conflicts stay out of the lookup queue'
    $null = $active.Remove($hidden)
    Assert-Result ($form.GetMethod('ReachableIp', $instance).Invoke($window, @($deviceGrid.Selected)) -eq '192.168.1.108') 'Removing a hidden adapter permits lookup again'
    $form.GetField('scanAdapterId', $instance).SetValue($window, 'demo-wifi')
    $form.GetMethod('OnConnect', $instance).Invoke($window, @($deviceGrid.Selected))
    $wait = [Diagnostics.Stopwatch]::StartNew()
    while ($form.GetField('busyConnecting', $instance).GetValue($window) -and $wait.ElapsedMilliseconds -lt 4000) {
        [Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 20
    }
    Assert-Result ($form.GetField('connectedKey', $instance).GetValue($window) -eq $first -and !$net::Pending -and !$net::AppliedIp -and $network.Text -eq 'Network settings unchanged') 'Demo Wi-Fi Connect leaves both adapters unchanged'
    $wifi = $demo::FakeAdapters()[1]
    $newWifi = $demo::FakeAdapters()[1]
    Assert-Result ($wifi.SameWifi($newWifi)) 'Unchanged Wi-Fi keeps the device list'
    $newWifi.Up = $false
    Assert-Result (!$wifi.SameWifi($newWifi)) 'A disconnected radio is stale even if it keeps its IP'
    $newWifi.Up = $true
    $newWifi.Gateways.Add('192.168.1.1')
    Assert-Result (!$wifi.SameWifi($newWifi)) 'Changed gateway invalidates Wi-Fi results'
    $newWifi.Gateways.Clear()
    $newWifi.Addrs[0] = [Collections.Generic.KeyValuePair[string,string]]::new('192.168.1.147','255.255.255.0')
    Assert-Result (!$wifi.SameWifi($newWifi)) 'New DHCP address invalidates Wi-Fi results'
    $form.GetField('scannedWifi', $instance).SetValue($window, $wifi)
    $form.GetField('snapshot', $instance).SetValue($window, $devices.Snapshot())
    $wlan = $app.GetType('IPFinder.WifiCards')
    try {
        $wlan::Changed = $true   # another network even though the adapter, address and mask all match
        $canSave = $form.GetMethod('CheckTicks', $instance).Invoke($window, $null)
        Assert-Result (!$canSave) 'A pending export cannot save results from the previous Wi-Fi network'
        Assert-Result (!$deviceGrid.Rows.Count -and !$form.GetField('connect', $instance).GetValue($window).Enabled -and !$form.GetField('export', $instance).GetValue($window).Enabled) 'Changed Wi-Fi clears results, Connect and Export even on the same subnet'
    } finally { $wlan::Changed = $false }
    $devices.Clear()
    $deviceGrid.RefreshRows($devices.Snapshot(), '')
    $chosen.SetValue($window, 'demo')
    $form.GetMethod('SelectMode', $instance).Invoke($window, @($true))
    $result = $form.GetField('result', $instance)
    $nameLine = $form.GetField('nameLine', $instance).GetValue($window)
    $portLine = $form.GetField('portLine', $instance).GetValue($window)
    $heading = $form.GetField('heading', $instance).GetValue($window)
    $result.SetValue($window, $unnamed)
    $form.GetMethod('UpdateAll', $instance).Invoke($window, $null)
    Assert-Result ($heading.Text.Contains('Switch identified') -and $nameLine.Text -eq 'Not advertised' -and $portLine.Text -eq '12') 'Missing switch name is never filled from a MAC'
    $result.SetValue($window, $noPort)
    $form.GetMethod('UpdateAll', $instance).Invoke($window, $null)
    Assert-Result ($nameLine.Text -eq 'S1' -and $portLine.Text -eq 'Not advertised') 'A missing port stays unknown'
    $localId.IsBridge = $false
    $result.SetValue($window, $localId)
    $form.GetMethod('UpdateAll', $instance).Invoke($window, $null)
    Assert-Result ($heading.Text.Contains('Switch unconfirmed')) 'A neighbour alone does not identify a switch'

    $net::AppliedIp = $demo::FakeConnect('192.0.2.88')
    $window.Close()
    Assert-Result ($window.IsDisposed -and !$net::Pending -and !$net::AppliedIp) 'Closing with a temporary IP restores the original demo settings'

    # Simulate a slow adapter restart while closing.
    $window = [Activator]::CreateInstance($form, [object[]]@($true))
    $null = $window.Handle
    $form.GetMethod('SelectMode', $instance).Invoke($window, @($true))
    $restart = [Threading.Tasks.TaskCompletionSource[string]]::new()
    $form.GetField('blinkTask', $instance).SetValue($window, $restart.Task)
    $window.Close()
    Assert-Result (!$window.IsDisposed -and $form.GetField('stopBlink', $instance).GetValue($window)) 'Close requests a stop and waits for Blink'
    $window.Close()
    Assert-Result (!$window.IsDisposed) 'A second close still waits for Blink'
    $restart.SetResult($null)
    $form.GetMethod('UpdateAll', $instance).Invoke($window, $null)
    [Windows.Forms.Application]::DoEvents()
    Assert-Result $window.IsDisposed 'Window closes when Blink finishes'
}
finally {
    $window.Dispose()
    $net::DemoMode = $false
}

# Pktmon fallback adapter matching: multi-layer NIC works, Wi-Fi-only never leaks, identical dongle picks by MAC.
$pktmon = $app.GetType('IPFinder.Pktmon')
$m1 = $pktmon::MatchInterfaces([string[]]@('Wi-Fi 11-22-33-44-55-66', 'Realtek USB GbE 00-E0-4C-68-01-02', 'Realtek USB GbE 00:E0:4C:68:01:02'), $adapter)
Assert-Result ($m1.Count -eq 2 -and $m1.Contains(1) -and $m1.Contains(2) -and !$m1.Contains(0)) 'Multi-layer NIC matches only selected adapter'
$m2 = $pktmon::MatchInterfaces([string[]]@('Intel Wi-Fi 6E 11-22-33-44-55-66'), $adapter)
Assert-Result ($m2.Count -eq 0) 'Wi-Fi-only fallback capture never leaks'
$m3 = $pktmon::MatchInterfaces([string[]]@('Realtek USB GbE 00-E0-4C-68-99-99', 'Realtek USB GbE 00-E0-4C-68-01-02'), $adapter)
Assert-Result ($m3.Count -eq 1 -and $m3.Contains(1)) 'Identical USB dongle matches by MAC'

# Default logins: a keyword inside a longer word is a different company or model.
$static = [Reflection.BindingFlags]'Static,NonPublic'
$credsType = $app.GetType('IPFinder.Creds')
$builtIn = $credsType.GetMethod('Parse', $static).Invoke($null, (, [string[]]$credsType.GetField('BuiltIn', $static).GetValue($null)))
foreach ($maker in 'Actiontec', 'Shenzhen Shidean Legrand', 'SHENZHEN MERCURY', 'Stereotaxis') {
    Assert-Result ($credsType::LookupIn($builtIn, $maker, [string[]]@(), $true) -eq $null) "No default login for $maker"
}
Assert-Result ($credsType::LookupIn($builtIn, 'Unknown maker', [string[]]@('IPC-T42N'), $true) -eq $null) 'Model T42N is not a 2N intercom'
foreach ($maker in 'ACTi', 'HID', '2N', 'Mercury Security', 'Axis', 'Hikvision', 'Dahua') {
    Assert-Result ($credsType::LookupIn($builtIn, $maker, [string[]]@(), $true) -ne $null) "Default login still found for $maker"
}

# Creds skips Bosch camera entry for non-ONVIF panels but keeps checking later custom entries.
$credType = $app.GetType('IPFinder.Cred')
$c1 = [Activator]::CreateInstance($credType); $c1.Match = 'bosch'; $c1.Vendor = 'Bosch'; $c1.User = 'service'; $c1.Pass = '(set)'
$c2 = [Activator]::CreateInstance($credType); $c2.Match = 'b8512'; $c2.Vendor = 'Bosch Panel'; $c2.User = 'panel'; $c2.Pass = 'test'
$credArray = [Array]::CreateInstance($credType, 2); $credArray.SetValue($c1, 0); $credArray.SetValue($c2, 1)
$creds = $app.GetType('IPFinder.Creds')
$found = $creds::LookupIn($credArray, 'Bosch Security', [string[]]@('B8512G'), $false)
Assert-Result ($found -ne $null -and $found.User -eq 'panel') 'Custom entry after Bosch still matches non-camera panel'
$none = $creds::LookupIn($credArray, 'Bosch Security', [string[]]@('B426'), $false)
Assert-Result ($none -eq $null) 'Bosch camera login stays hidden for non-camera panel'
