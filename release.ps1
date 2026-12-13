# Publishes a GitHub release of both programs for the version in Directory.Build.props.
#
#   .\release.ps1 [-Repository owner/name] [-Notes "text"] [-DryRun]
#
# Before running: set <Version> in Directory.Build.props, commit, and push. The script refuses to go on when the working
# tree has changes, when HEAD isn't what the remote branch has, or when release v<version> already exists. It builds both
# programs with no support address and with UpdateRepository set to the repository, creates the release as a draft,
# uploads SimpleLedger.exe and Portage.exe, checks their sizes, and then publishes it. -DryRun does everything except
# creating the release and uploading.
#
# The GitHub token comes from $env:GITHUB_TOKEN, or else from Git Credential Manager. It is never printed or saved.

param(
    [string]$Repository,
    [string]$Notes,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

function Stop-Release([string]$message) {
    Write-Host ''
    Write-Host "Stopped: $message" -ForegroundColor Red
    exit 1
}

function Invoke-Git {
    $output = & git -C $root @args
    if ($LASTEXITCODE -ne 0) { throw "git $($args -join ' ') failed (exit code $LASTEXITCODE)." }
    return $output
}

function Get-ReleaseVersion {
    [xml]$props = Get-Content (Join-Path $root 'Directory.Build.props') -Raw
    $version = ($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ }) | Select-Object -First 1
    if (-not $version -or $version -notmatch '^\d+\.\d+\.\d+$') { Stop-Release "Directory.Build.props has no <Version> like 1.2.0 (found '$version')." }
    return $version.Trim()
}

# "owner/name" from an https (https://github.com/owner/name.git) or ssh (git@github.com:owner/name.git) remote.
function Get-RepositoryFromRemote([string]$url) {
    if ($url -match 'github\.com[:/]+([^/]+)/([^/]+?)(\.git)?/?$') { return "$($Matches[1])/$($Matches[2])" }
    return $null
}

function Get-LocalSupportEmail {
    $local = Join-Path $root 'Local.props'
    if (-not (Test-Path $local)) { return '' }
    [xml]$props = Get-Content $local -Raw
    $email = ($props.Project.PropertyGroup | ForEach-Object { $_.SupportEmail } | Where-Object { $_ }) | Select-Object -First 1
    if ($email) { return $email.Trim() }
    return ''
}

function Get-GitHubToken {
    if ($env:GITHUB_TOKEN) { return $env:GITHUB_TOKEN }
    $answer = "protocol=https`nhost=github.com`n`n" | & git credential fill 2>$null
    $password = $answer | Where-Object { $_ -like 'password=*' } | Select-Object -First 1
    if (-not $password) { return $null }
    return $password.Substring('password='.Length)
}

function Get-Headers([string]$token) {
    return @{
        Authorization          = "Bearer $token"
        Accept                 = 'application/vnd.github+json'
        'X-GitHub-Api-Version' = '2022-11-28'
        'User-Agent'           = 'release-script'
    }
}

function Get-StatusCode($errorRecord) {
    $response = $errorRecord.Exception.Response
    if ($null -eq $response) { return 0 }
    return [int]$response.StatusCode
}

# Runs a web call, retrying with back-off when the connection fails or GitHub answers 5xx. 4xx answers are not retried.
function Invoke-WithRetry([string]$what, [scriptblock]$call, [int]$attempts = 6) {
    $delay = 3
    for ($attempt = 1; ; $attempt++) {
        try {
            return & $call
        }
        catch {
            $status = Get-StatusCode $_
            if (($status -ge 400 -and $status -lt 500) -or $attempt -ge $attempts) { throw }
            Write-Host "  $what failed ($($_.Exception.Message)); trying again in $delay s (attempt $($attempt + 1) of $attempts)"
            Start-Sleep -Seconds $delay
            $delay = [Math]::Min($delay * 2, 60)
        }
    }
}

# True when GitHub has a release (draft or not) or the remote has a tag with this name.
function Test-ReleaseExists([string]$repository, [string]$tag, [hashtable]$headers) {
    $remoteTag = Invoke-Git ls-remote --tags origin "refs/tags/$tag"
    if ($remoteTag) { return $true }
    try {
        Invoke-WithRetry 'Looking for an existing release' {
            Invoke-RestMethod -Uri "https://api.github.com/repos/$repository/releases/tags/$tag" -Headers $headers -Method Get
        } | Out-Null
        return $true
    }
    catch {
        if ((Get-StatusCode $_) -eq 404) {
            # releases/tags/... doesn't list drafts, so look through them too.
            $releases = Invoke-WithRetry 'Listing releases' {
                Invoke-RestMethod -Uri "https://api.github.com/repos/$repository/releases?per_page=100" -Headers $headers -Method Get
            }
            return [bool]($releases | Where-Object { $_.tag_name -eq $tag -or $_.name -eq $tag })
        }
        throw
    }
}

# True when the file contains the text in UTF-8 or UTF-16LE.
function Test-FileContains([string]$path, [string]$text) {
    $latin1 = [Text.Encoding]::GetEncoding(28591)
    $haystack = $latin1.GetString([IO.File]::ReadAllBytes($path))
    foreach ($encoding in [Text.Encoding]::UTF8, [Text.Encoding]::Unicode) {
        $needle = $latin1.GetString($encoding.GetBytes($text))
        if ($haystack.IndexOf($needle, [StringComparison]::Ordinal) -ge 0) { return $true }
    }
    return $false
}

# Builds each program into its own empty build folder, so the compiled assemblies found there are exactly the ones
# packed into that exe. Inside the exe they are compressed, which hides their text from a scan of the exe itself.
function Build-Programs([string]$repository, [string]$folder, [string]$supportEmail = '') {
    $built = @()
    foreach ($app in @(@{ Project = 'Ledger.App'; Exe = 'SimpleLedger.exe' }, @{ Project = 'Portage.App'; Exe = 'Portage.exe' })) {
        Write-Host "Building $($app.Exe) ..."
        $project = Join-Path $root "src\$($app.Project)"
        $out = Join-Path $folder $app.Project
        $artifacts = Join-Path $folder "build-$($app.Project)"
        dotnet publish $project -c Release -o $out --nologo -v quiet "-p:SupportEmail=$supportEmail" "-p:UpdateRepository=$repository" "-p:ArtifactsPath=$artifacts"
        if ($LASTEXITCODE -ne 0) { Stop-Release "building $($app.Exe) failed." }
        $assemblies = @(Get-ChildItem (Join-Path $artifacts 'obj') -Recurse -Filter *.dll | ForEach-Object FullName)
        if ($assemblies.Count -eq 0) { Stop-Release "no compiled assemblies were found for $($app.Exe), so it can't be checked." }
        $built += [pscustomobject]@{ Name = $app.Exe; Path = (Join-Path $out $app.Exe); Assemblies = $assemblies }
    }
    return $built
}

# True when the exe or any of the assemblies compiled into it contains the text.
function Test-ProgramContains($program, [string]$text) {
    foreach ($path in @($program.Path) + $program.Assemblies) {
        if (Test-FileContains $path $text) { return $true }
    }
    return $false
}

function Main {
    $version = Get-ReleaseVersion
    $tag = "v$version"

    if (-not $Repository) {
        $remote = (Invoke-Git remote get-url origin | Select-Object -First 1).Trim()
        $Repository = Get-RepositoryFromRemote $remote
        if (-not $Repository) { Stop-Release "the origin remote isn't a GitHub repository; pass -Repository owner/name." }
    }
    if ($Repository -notmatch '^[A-Za-z0-9-]+/[A-Za-z0-9._-]+$') { Stop-Release "-Repository must look like owner/name (got '$Repository')." }
    Write-Host "Release $tag of $Repository$(if ($DryRun) { ' (dry run: nothing will be created or uploaded)' })"

    if (Invoke-Git status --porcelain) { Stop-Release 'the working tree has changes. Commit or remove them first.' }
    $head = (Invoke-Git rev-parse HEAD).Trim()
    $branch = (Invoke-Git rev-parse --abbrev-ref HEAD).Trim()
    if ($branch -eq 'HEAD') { Stop-Release 'HEAD is not on a branch.' }
    $remoteHead = Invoke-Git ls-remote origin "refs/heads/$branch"
    if (-not $remoteHead) { Stop-Release "the remote has no branch '$branch'. Push it first." }
    if (($remoteHead -split '\s+')[0] -ne $head) { Stop-Release "HEAD ($($head.Substring(0, 7))) isn't what origin/$branch has. Push (or pull) first." }

    $token = Get-GitHubToken
    if (-not $token) { Stop-Release 'no GitHub token. Set $env:GITHUB_TOKEN, or sign in to GitHub through Git Credential Manager.' }
    $headers = Get-Headers $token

    if (Test-ReleaseExists $Repository $tag $headers) { Stop-Release "a release or tag $tag already exists. Raise <Version> in Directory.Build.props." }

    $folder = Join-Path $env:TEMP ("simple-ledger-release-$version-" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    $built = Build-Programs $Repository $folder

    # The scan has to see the repository name the build put in; if it can't, it can't vouch for anything being absent.
    foreach ($file in $built) {
        if (-not (Test-ProgramContains $file $Repository)) { Stop-Release "the check couldn't find the built-in settings in $($file.Name), so it can't be trusted. Nothing was published." }
    }
    $privateEmail = Get-LocalSupportEmail
    if ($privateEmail) {
        foreach ($file in $built) {
            if (Test-ProgramContains $file $privateEmail) { Stop-Release "$($file.Name) contains the support address from Local.props. Nothing was published." }
        }
        Write-Host 'Checked: the support address from Local.props is not in the programs.'
    }
    foreach ($file in $built) { '{0,-20} {1,8:N1} MB  {2}' -f $file.Name, ((Get-Item $file.Path).Length / 1MB), $file.Path | Write-Host }

    if ($DryRun) {
        Write-Host ''
        Write-Host "Dry run finished. A real run would create $tag at $($head.Substring(0, 7)) and upload the two files above."
        return
    }

    Write-Host "Creating draft release $tag ..."
    $body = @{ tag_name = $tag; target_commitish = $head; name = $tag; draft = $true }
    if ($Notes) { $body.body = $Notes } else { $body.generate_release_notes = $true }
    $json = $body | ConvertTo-Json
    $release = Invoke-WithRetry 'Creating the release' {
        Invoke-RestMethod -Uri "https://api.github.com/repos/$Repository/releases" -Headers $headers -Method Post -Body $json -ContentType 'application/json'
    }

    foreach ($file in $built) {
        Write-Host "Uploading $($file.Name) ..."
        Invoke-WithRetry "Uploading $($file.Name)" {
            # A failed attempt can leave a broken asset behind under the same name.
            $existing = Invoke-RestMethod -Uri "https://api.github.com/repos/$Repository/releases/$($release.id)/assets" -Headers $headers -Method Get
            foreach ($asset in @($existing | Where-Object { $_.name -eq $file.Name })) {
                Invoke-RestMethod -Uri "https://api.github.com/repos/$Repository/releases/assets/$($asset.id)" -Headers $headers -Method Delete | Out-Null
            }
            Invoke-RestMethod -Uri "https://uploads.github.com/repos/$Repository/releases/$($release.id)/assets?name=$($file.Name)" `
                -Headers $headers -Method Post -InFile $file.Path -ContentType 'application/octet-stream' -TimeoutSec 1800
        } | Out-Null
    }

    $assets = Invoke-WithRetry 'Checking the uploads' {
        Invoke-RestMethod -Uri "https://api.github.com/repos/$Repository/releases/$($release.id)/assets" -Headers $headers -Method Get
    }
    foreach ($file in $built) {
        $asset = @($assets | Where-Object { $_.name -eq $file.Name -and $_.state -eq 'uploaded' }) | Select-Object -First 1
        $expected = (Get-Item $file.Path).Length
        if (-not $asset -or [long]$asset.size -ne $expected) {
            Stop-Release "$($file.Name) on GitHub is $(if ($asset) { "$($asset.size) bytes" } else { 'missing' }), expected $expected bytes. The release is still a draft: fix it on GitHub or delete it and run again."
        }
    }
    Write-Host 'Checked: both uploads have the right size.'

    $published = Invoke-WithRetry 'Publishing the release' {
        Invoke-RestMethod -Uri "https://api.github.com/repos/$Repository/releases/$($release.id)" -Headers $headers -Method Patch `
            -Body (@{ draft = $false } | ConvertTo-Json) -ContentType 'application/json'
    }
    Write-Host ''
    Write-Host "Published: $($published.html_url)" -ForegroundColor Green
}

# Dot-sourcing the script loads the functions without running anything.
if ($MyInvocation.InvocationName -ne '.') { Main }
