# Copies a verified, published release zip to gs://<bucket>/revit/. Called only by publish-to-gcs.yml.
#
# Order matters. Users only ever see the alias, so it moves last:
#   1. revit/releases/<v>/HVAKR-Revit-Plugin-<v>.zip  immutable, never overwritten
#   2. revit/HVAKR-Revit-Plugin.zip                   stable alias, server-side copy of (1)
# Each step is verified over public HTTPS before the next one starts. A rerun is safe:
# an identical immutable object is accepted, and the alias is rewritten with the same bytes.
# No revit/latest.json is written: no plugin reads it since the self-update code was deleted.
param(
    [Parameter(Mandatory = $true)]
    [string]$Zip,

    [Parameter(Mandatory = $true)]
    [string]$Version,

    [string]$Bucket = "hvakr-desktop-releases",

    [string]$PublicBaseUrl = "https://storage.googleapis.com"
)

$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $true
Add-Type -AssemblyName System.IO.Compression.FileSystem

$public = "$PublicBaseUrl/$Bucket"
$immutable = "revit/releases/$Version/HVAKR-Revit-Plugin-$Version.zip"
$alias = "revit/HVAKR-Revit-Plugin.zip"
$hash = (Get-FileHash $Zip -Algorithm SHA256).Hash.ToLowerInvariant()
$work = Join-Path ([System.IO.Path]::GetTempPath()) "HVAKR.Publish.$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Force $work | Out-Null

# This workflow owns revit/ only. Never write anywhere else in the bucket (desktop/ belongs to another app).
function Get-RevitUri([string]$Object) {
    if (!$Object.StartsWith("revit/")) { throw "Refusing to write outside revit/: $Object" }
    "gs://$Bucket/$Object"
}

# Downloads the public object and returns its local path, or $null if it does not exist.
function Save-PublicObject([string]$Object) {
    $path = Join-Path $work ([guid]::NewGuid().ToString("N"))
    try {
        Invoke-WebRequest "$public/$Object" -OutFile $path -Headers @{ "Cache-Control" = "no-cache" }
    } catch {
        if ($_.Exception.Response.StatusCode.value__ -eq 404) { return $null }
        throw
    }
    $path
}

# SHA256 of the public object, or $null if it does not exist.
function Get-PublicHash([string]$Object) {
    $path = Save-PublicObject $Object
    if ($path) { (Get-FileHash $path -Algorithm SHA256).Hash.ToLowerInvariant() }
}

# Version the stable alias serves, read from its PackageContents.xml, or $null if there is no alias yet.
# Every alias is a copy of a zip that Test-Bundle.ps1 checked, so its AppVersion is the release version.
function Get-AliasVersion {
    $path = Save-PublicObject $alias
    if (!$path) { return $null }
    $archive = [System.IO.Compression.ZipFile]::OpenRead($path)
    try {
        $reader = [System.IO.StreamReader]::new($archive.GetEntry("HVAKR.bundle/PackageContents.xml").Open())
        try { [xml]$package = $reader.ReadToEnd() } finally { $reader.Dispose() }
    } finally {
        $archive.Dispose()
    }
    [version]$package.ApplicationPackage.AppVersion
}

try {
    # 1. Immutable versioned zip.
    $existing = Get-PublicHash $immutable
    if ($null -eq $existing) {
        gcloud storage cp $Zip (Get-RevitUri $immutable) --if-generation-match=0 --cache-control="public, max-age=31536000, immutable" --content-type=application/zip
    } elseif ($existing -ne $hash) {
        throw "$immutable already exists with SHA256 $existing, not $hash. Immutable objects are never overwritten."
    } else {
        Write-Host "$immutable already published with the same SHA256."
    }
    if ((Get-PublicHash $immutable) -ne $hash) { throw "Public $immutable does not match SHA256 $hash." }

    # Publishing an older patch after a newer release must not roll users back.
    $current = Get-AliasVersion
    if ($current -and $current -gt [version]$Version) {
        Write-Host "::notice::$alias already serves $current, newer than $Version. Leaving the alias alone."
        return
    }

    # 2. Stable alias, copied server-side from the verified immutable object.
    gcloud storage cp (Get-RevitUri $immutable) (Get-RevitUri $alias) --cache-control="no-cache" --content-type=application/zip
    if ((Get-PublicHash $alias) -ne $hash) { throw "Public $alias does not match SHA256 $hash." }

    Write-Host "Published $Version. SHA256 $hash"
} finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
