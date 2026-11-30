# Fake Sophos captive portal on localhost for testing BITS Autologin without touching the real campus session.
# Accounts: "good" (or -User) with password "ok" works, anything else is "Invalid user name/password". GET /kick logs the session out.
param([int]$Port = 8099, [int]$Minutes = 5, [string]$User = "good")
$l = New-Object Net.HttpListener
$l.Prefixes.Add("http://localhost:$Port/")
$l.Start()
$loggedIn = $false
$end = (Get-Date).AddMinutes($Minutes)
while ((Get-Date) -lt $end) {
    $task = $l.GetContextAsync()
    while (-not $task.Wait(500)) { if ((Get-Date) -ge $end) { break } }
    if (-not $task.IsCompleted) { break }
    $ctx = $task.Result; $req = $ctx.Request; $res = $ctx.Response
    $body = ''; $code = 200
    switch -Regex ($req.Url.AbsolutePath) {
        '^/probe'            { if ($loggedIn) { $code = 204 } else { $body = "<form id='portal_url' action='http://localhost:$Port/httpclient.html' method='POST'>" } }
        '^/httpclient\.html' { $body = "<script src='/javascript/validation/httpclient.js'></script>" }
        '^/login\.xml'       {
            $form = (New-Object IO.StreamReader $req.InputStream).ReadToEnd()
            if ($form -match "username=$([regex]::Escape($User))&password=ok&") { $loggedIn = $true; $body = "<requestresponse><status><![CDATA[LIVE]]></status><message><![CDATA[You are signed in as {username}]]></message></requestresponse>" }
            else { $body = "<requestresponse><status><![CDATA[LOGIN]]></status><message><![CDATA[Login failed. Invalid user name/password.]]></message></requestresponse>" }
        }
        '^/live'             { $body = "<liverequestresponse><ack><![CDATA[$(if ($loggedIn) {'ack'} else {'login_again'})]]></ack></liverequestresponse>" }
        '^/kick'             { $loggedIn = $false; $body = 'kicked' }
    }
    "$(Get-Date -Format HH:mm:ss) $($req.HttpMethod) $($req.Url.AbsolutePath) -> $code loggedIn=$loggedIn" | Write-Output
    $res.StatusCode = $code
    $b = [Text.Encoding]::UTF8.GetBytes($body)
    if ($b.Length) { $res.OutputStream.Write($b, 0, $b.Length) }
    $res.Close()
}
$l.Stop()
