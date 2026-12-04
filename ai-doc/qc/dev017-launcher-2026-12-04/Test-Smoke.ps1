param([Parameter(Mandatory)][string]$Launcher)
$ErrorActionPreference='Stop'
$tokens=$null; $errors=$null
$ast=[Management.Automation.Language.Parser]::ParseFile($Launcher,[ref]$tokens,[ref]$errors)
if($errors.Count){throw 'Launcher syntax invalid'}
$definition=$ast.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Confirm-WorkflowSmoke'},$false)
if(!$definition){throw 'Smoke helper is missing'}
. ([scriptblock]::Create($definition.Extent.Text))

$fixture=Start-Job {
    $ErrorActionPreference='Stop'
    $listener=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
    $listener.Start()
    $listener.LocalEndpoint.Port
    try {
        for($i=0;$i -lt 4;$i++) {
            $client=$listener.AcceptTcpClient()
            try {
                $client.ReceiveTimeout=5000
                $stream=$client.GetStream()
                $reader=[IO.StreamReader]::new($stream)
                $request=$reader.ReadLine()
                do {$line=$reader.ReadLine()} while($line)
                $status='409 Conflict'
                $localized=-join ([char]0x5716,[char]0x6A94,[char]0x4E2D,[char]0x5FC3)
                $body='{"title":"' + $localized + '","code":"WORKFLOW_EXPIRED"}'
                if($request -match ' /bad-http '){$status='500 Internal Server Error'}
                elseif($request -match ' /bad-code '){$body=$body.Replace('WORKFLOW_EXPIRED','OTHER_ERROR')}
                elseif($request -match ' /broken-json '){$body='not JSON'}
                elseif($request -notmatch ' /good '){throw 'Unexpected fixture request'}
                $payload=[Text.Encoding]::UTF8.GetBytes($body)
                $header=[Text.Encoding]::ASCII.GetBytes("HTTP/1.1 $status`r`nContent-Type: application/problem+json`r`nContent-Length: $($payload.Length)`r`nConnection: close`r`n`r`n")
                $stream.Write($header,0,$header.Length)
                $stream.Write($payload,0,$payload.Length)
            } finally { $client.Dispose() }
        }
    } finally { $listener.Stop() }
}
try {
    $port=$null; $end=[DateTime]::UtcNow.AddSeconds(10)
    do {
      $port=Receive-Job -Job $fixture
      if(!$port){Start-Sleep -Milliseconds 100}
    } while(!$port -and [DateTime]::UtcNow -lt $end)
    if(!$port){throw 'Isolated fixture did not start'}
    $base="http://127.0.0.1:$port"
    Confirm-WorkflowSmoke "$base/good"
    'PASS: UTF-8 Chinese JSON with correct HTTP status and code'
    $cases=[ordered]@{'bad-http'='expected 409';'bad-code'='expected WORKFLOW_EXPIRED';'broken-json'='ConvertFromJsonCommand'}
    foreach($caseName in $cases.Keys){
        try { Confirm-WorkflowSmoke "$base/$caseName"; throw "Unexpected pass for $caseName" }
        catch {
            if(($_.Exception.Message + ' ' + $_.FullyQualifiedErrorId) -notlike ('*'+$cases[$caseName]+'*')){throw}
            "PASS: rejected $caseName"
        }
    }
    Receive-Job -Job $fixture -Wait
} finally { Remove-Job -Job $fixture -Force }
