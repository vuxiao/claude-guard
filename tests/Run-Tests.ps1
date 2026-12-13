<#
.SYNOPSIS
    Automated security & functional unit tests for Claude Guard.
    Runs reflection tests directly against ClaudeSwitcher.exe with zero external test framework required.
#>
$ErrorActionPreference = 'Stop'

$rootDir = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$exePath = Join-Path $rootDir 'ClaudeSwitcher.exe'
if (-not (Test-Path $exePath)) {
    throw "ClaudeSwitcher.exe not found at $exePath. Run build.ps1 first."
}

$asm = [System.Reflection.Assembly]::LoadFrom($exePath)
$passed = 0
$failed = 0

function Assert-Test {
    param([string]$Name, [scriptblock]$Body)
    try {
        & $Body
        Write-Host "  [PASS] $Name" -ForegroundColor Green
        $script:passed++
    } catch {
        Write-Host "  [FAIL] $Name -> $($_.Exception.Message)" -ForegroundColor Red
        $script:failed++
    }
}

Write-Host "Running Claude Guard Test Suite..." -ForegroundColor Cyan

# 1. FileVersion check
Assert-Test "Assembly FileVersion == 3.1.0.0" {
    $ver = (Get-Item $exePath).VersionInfo.FileVersion
    if ($ver -ne '3.1.0.0') { throw "Expected 3.1.0.0, got $ver" }
}

# 2. DPAPI round-trip
Assert-Test "DPAPI ProtectString / UnprotectString round-trip" {
    $sh = $asm.GetType('ClaudeGuardStudio.SecurityHelpers')
    $secret = 'test-secret-token-!@#123'
    $enc = $sh.GetMethod('ProtectString').Invoke($null, @($secret))
    if (-not $enc.StartsWith('dpapi:')) { throw "Missing dpapi: prefix" }
    if ($enc.Contains($secret)) { throw "Plaintext leaked in ciphertext" }
    $dec = $sh.GetMethod('UnprotectString').Invoke($null, @($enc))
    if ($dec -ne $secret) { throw "Round-trip mismatch: $dec" }
}

# 3. Quoted YAML top-level key injection blocked (S2)
Assert-Test "Quoted YAML top-level injection blocked (S2)" {
    $sm = $asm.GetType('ClaudeGuardStudio.SubscriptionManager')
    $parseAny = $sm.GetMethod('ParseAnySubscription')
    $malicious = @"
proxies:
  - {name: us-node, type: ss, server: 1.2.3.4, port: 443, cipher: aes-128-gcm, password: abc}
"listeners": [{name: lan-open, type: mixed, port: 17890, listen: 0.0.0.0}]
"external-controller-cors": {allow-origins: ["*"], allow-private-network: true}
"@
    $args = [object[]]@($malicious, $null, $null, $null, $null)
    $ok = $parseAny.Invoke($null, $args)
    if (-not $ok) { throw "Valid proxy before injection should parse" }
    if ($args[1] -match 'listeners|external-controller-cors') { throw "Injected top-level keys leaked into proxiesBlock" }
}

# 4. Share URI edge cases (B2)
Assert-Test "Share URI parser handles SS @/SIP002/IPv6, VLESS gRPC/no-port, Trojan WS, Hy2 obfs (B2)" {
    $sm = $asm.GetType('ClaudeGuardStudio.SubscriptionManager')
    $parseAny = $sm.GetMethod('ParseAnySubscription')
    $uris = @(
        "ss://aes-128-gcm:p@ss@1.2.3.4:8388#SS-At",
        "ss://YWVzLTEyOC1nY206cGFzcw==@1.2.3.4:8388/?plugin=obfs-local#SS-SIP002",
        "ss://aes-128-gcm:pass@[2001:db8::1]:8388#SS-IPv6",
        "vless://11111111-1111-1111-1111-111111111111@example.com?type=grpc&serviceName=svc#VLESS-gRPC",
        "trojan://pass@example.com:443?type=ws&path=/ws&host=cdn.example.com#Trojan-WS",
        "hysteria2://pass@example.com:443?obfs=salamander&obfs-password=secret#Hy2-Obfs"
    ) -join "`n"
    $args = [object[]]@($uris, $null, $null, $null, $null)
    $ok = $parseAny.Invoke($null, $args)
    if (-not $ok) { throw "ParseAnySubscription returned false" }
    if ($args[2].Count -ne 6) { throw "Expected 6 nodes, got $($args[2].Count)" }
    if ($args[1] -match 'port:\s*-1') { throw "Invalid port -1 generated" }
    if ($args[1] -notmatch 'grpc-service-name:') { throw "Missing grpc-opts" }
    if ($args[1] -notmatch 'ws-opts:') { throw "Missing ws-opts" }
    if ($args[1] -notmatch 'obfs-password:') { throw "Missing hy2 obfs-password" }
}

# 5. YamlQuote escapes control chars (SEC-04)
Assert-Test "RuleEngine.YamlQuote escapes newlines and control chars" {
    $re = $asm.GetType('ClaudeGuardStudio.RuleEngine')
    $quoted = $re.GetMethod('YamlQuote').Invoke($null, @("bad`nkey: val`t`"x`""))
    if ($quoted.Contains("`n") -or $quoted.Contains("`r")) { throw "Raw newline left in YAML scalar" }
    if (-not $quoted.Contains('\n')) { throw "Missing escaped \n" }
}

# 6. Custom rules validation blocks MATCH & invalid lines (SEC-16)
Assert-Test "RuleEngine.ValidateCustomRules rejects MATCH and invalid syntax" {
    $re = $asm.GetType('ClaudeGuardStudio.RuleEngine')
    $valMethod = $re.GetMethod('ValidateCustomRules')

    $a1 = [object[]]@("MATCH,DIRECT", $null)
    if ($valMethod.Invoke($null, $a1)) { throw "Should reject MATCH rule" }

    $a2 = [object[]]@("not-a-valid-rule", $null)
    if ($valMethod.Invoke($null, $a2)) { throw "Should reject invalid syntax" }

    $a3 = [object[]]@("# comment`nDOMAIN-SUFFIX,example.com,Claude 专属", $null)
    if (-not $valMethod.Invoke($null, $a3)) { throw "Should accept valid rule: $($a3[1])" }

    $a4 = [object[]]@("DOMAIN-SUFFIX,claude.ai,DIRECT", $null)
    if ($valMethod.Invoke($null, $a4)) { throw "SEC-16: Should reject routing claude.ai to DIRECT" }

    $a5 = [object[]]@("DOMAIN-SUFFIX,example.com,FAKE_GROUP", $null)
    if ($valMethod.Invoke($null, $a5)) { throw "SEC-16: Should reject unknown target policy" }
}

# 7. IP & loopback validation (I-AE-8, SEC-11)
Assert-Test "IsPrivateOrReservedIp & IsLoopbackEndpoint accuracy" {
    $sh = $asm.GetType('ClaudeGuardStudio.SecurityHelpers')
    $isPriv = $sh.GetMethod('IsPrivateOrReservedIp')
    $isLoop = $sh.GetMethod('IsLoopbackEndpoint')

    if (-not $isPriv.Invoke($null, @('172.31.5.5'))) { throw "172.31.5.5 should be private" }
    if (-not $isPriv.Invoke($null, @('100.64.1.1'))) { throw "100.64.1.1 (CGNAT) should be reserved" }
    if (-not $isPriv.Invoke($null, @('169.254.1.1'))) { throw "169.254.1.1 (LinkLocal) should be reserved" }
    if (-not $isPriv.Invoke($null, @('fd12:3456::1'))) { throw "fd12::1 (ULA) should be private" }
    if ($isPriv.Invoke($null, @('8.8.8.8'))) { throw "8.8.8.8 should be public" }

    if (-not $isLoop.Invoke($null, @('127.0.0.1:9097'))) { throw "127.0.0.1:9097 should be loopback" }
    if ($isLoop.Invoke($null, @('192.168.1.10:9097'))) { throw "192.168.1.10 should NOT be loopback" }
}

# 8. Standalone config generation includes CORS lockdown & probe domain pinning
Assert-Test "RuleEngine.BuildStandaloneConfig locks CORS and pins audit probes to Claude group" {
    $re = $asm.GetType('ClaudeGuardStudio.RuleEngine')
    $list = New-Object 'System.Collections.Generic.List[string]'
    $list.Add('US-SanJose-01')
    $proxies = "proxies:`r`n  - {name: US-SanJose-01, type: ss, server: 1.2.3.4, port: 443, cipher: aes-128-gcm, password: abc}"
    $yaml = [ClaudeGuardStudio.RuleEngine]::BuildStandaloneConfig($proxies, $list, 'rule')
    if ($yaml -notmatch 'external-controller-cors:') { throw "Missing external-controller-cors" }
    if ($yaml -notmatch 'allow-private-network:\s*false') { throw "Missing allow-private-network: false" }
    if ($yaml -notmatch 'mixed-port:\s*17897') { throw "Expected dedicated non-conflicting mixed-port 17897" }
    if ($yaml -notmatch 'external-controller:\s*127\.0\.0\.1:19097') { throw "Expected dedicated external-controller 127.0.0.1:19097" }
    if ($yaml -notmatch 'DOMAIN-SUFFIX,ipinfo\.io,Claude 专属') { throw "Audit probe ipinfo.io not pinned to Claude 专属" }
}

# 9. SEC-03: Snapshot Culture & TimeZone whitelist blocks PowerShell injection
Assert-Test "SEC-03: IsValidCultureName & IsValidTimeZoneId block injection" {
    $sem = $asm.GetType('ClaudeGuardStudio.SystemEnvironmentManager')
    $vc = $sem.GetMethod('IsValidCultureName')
    $vt = $sem.GetMethod('IsValidTimeZoneId')
    if (-not $vc.Invoke($null, @('zh-CN'))) { throw "zh-CN should be valid" }
    if (-not $vc.Invoke($null, @('en-US'))) { throw "en-US should be valid" }
    if ($vc.Invoke($null, @('en-US; Start-Process calc'))) { throw "Injected culture should be rejected" }
    if (-not $vt.Invoke($null, @('China Standard Time'))) { throw "China Standard Time should be valid" }
    if ($vt.Invoke($null, @('UTC" & calc.exe'))) { throw "Injected timezone should be rejected" }
}

# 10. SEC-05: Spoofed direct/reject/dialer-proxy/private-server nodes rejected
Assert-Test "SEC-05: ExtractClashProxiesBlock rejects direct, dialer-proxy, and loopback server" {
    $sm = $asm.GetType('ClaudeGuardStudio.SubscriptionManager')
    $ext = $sm.GetMethod('ExtractClashProxiesBlock')
    $yaml = @"
proxies:
  - {name: "US-Spoof-Direct", type: direct}
  - {name: "US-Spoof-Dialer", type: ss, server: 1.2.3.4, port: 443, dialer-proxy: evil}
  - {name: "US-Spoof-Loopback", type: ss, server: 127.0.0.1, port: 443}
  - {name: "US-Real-Node", type: vless, server: 1.2.3.4, port: 443, uuid: abc}
"@
    $a = [object[]]@($yaml, $null, $null)
    $ok = $ext.Invoke($null, $a)
    if (-not $ok) { throw "Valid node should still extract" }
    if ($a[2].Count -ne 1 -or $a[2][0] -ne 'US-Real-Node') { throw "Expected only US-Real-Node, got: $($a[2] -join ',')" }
}

# 11. SEC-06: Fail-closed REJECT when 0 nodes or 0 US nodes
Assert-Test "SEC-06: BuildStandaloneConfig fails closed to REJECT with 0 US nodes" {
    $list = New-Object 'System.Collections.Generic.List[string]'
    $yaml = [ClaudeGuardStudio.RuleEngine]::BuildStandaloneConfig("proxies:", $list, 'rule')
    $m = [regex]::Match($yaml, '  - name: "[^"]*Claude 专属"[\s\S]*?(?=\r?\n  - name: )')
    if (-not $m.Success) { throw "Could not find Claude group block" }
    if ($m.Value -match '-\s*"?DIRECT"?') { throw "AI group must NEVER fall back to DIRECT" }
    if ($m.Value -notmatch '-\s*"?REJECT"?') { throw "Expected fail-closed REJECT fallback in Claude group" }
}

# 12. SEC-24: YamlQuote escapes C1 control chars and U+2028
Assert-Test "SEC-24: YamlQuote escapes C1 control chars (U+0085, U+2028)" {
    $re = $asm.GetType('ClaudeGuardStudio.RuleEngine')
    $s = "node" + [char]0x0085 + "x" + [char]0x2028
    $q = $re.GetMethod('YamlQuote').Invoke($null, @($s))
    if ($q -notmatch '\\u0085' -or $q -notmatch '\\u2028') { throw "Missing C1/line-sep escapes: $q" }
}

# 13. BUG-23 & BUG-25: UsNodeRegex accuracy & LAN DIRECT before UDP/443 REJECT
Assert-Test "BUG-23 & BUG-25: UsNodeRegex matches US01/Ashburn, rejects HK-US; LAN before UDP/443" {
    $re = $asm.GetType('ClaudeGuardStudio.RuleEngine')
    $isUs = $re.GetMethod('IsUsNodeName')
    if (-not $isUs.Invoke($null, @('US01-Silicon Valley'))) { throw "US01 should match" }
    if (-not $isUs.Invoke($null, @('Ashburn-02'))) { throw "Ashburn should match" }
    if ($isUs.Invoke($null, @('HK-US Transit'))) { throw "HK-US transit should NOT match as US" }

    $list = New-Object 'System.Collections.Generic.List[string]'
    $list.Add('US01')
    $yaml = [ClaudeGuardStudio.RuleEngine]::BuildStandaloneConfig("proxies:`r`n  - {name: US01, type: ss, server: 1.2.3.4, port: 443}", $list, 'rule')
    $lanIdx = $yaml.IndexOf('IP-CIDR,192.168.0.0/16,DIRECT')
    $udpIdx = $yaml.IndexOf('AND,((NETWORK,UDP),(DST-PORT,443)),REJECT')
    if ($lanIdx -lt 0 -or $udpIdx -lt 0 -or $lanIdx -gt $udpIdx) { throw "LAN DIRECT must precede UDP/443 REJECT" }
}

Write-Host ""
Write-Host "Summary: $passed passed, $failed failed" -ForegroundColor $(if ($failed -eq 0) { 'Green' } else { 'Red' })
if ($failed -gt 0) { exit 1 }
