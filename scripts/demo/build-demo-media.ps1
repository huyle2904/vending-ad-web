<#
Builds the showcase ad videos that seed-showcase-postgres.sql points at.

Each still in scripts/demo/media becomes a 1280x720 H.264 loop with a slow push-in,
plus a matching .jpg thumbnail, under wwwroot/uploads/demo (gitignored).
Needs ffmpeg on PATH or -FfmpegPath.
#>
param(
    [string]$FfmpegPath = "ffmpeg",
    [string]$OutDir = (Join-Path $PSScriptRoot "..\..\VendingAdSolution\VendingAdSystem\wwwroot\uploads\demo")
)

$ErrorActionPreference = "Stop"

# Keep these lengths in step with the showcase_media table in seed-showcase-postgres.sql.
$clips = [ordered]@{
    "cold-brew-launch"         = 15
    "summer-sale"              = 10
    "pay-by-qr"                = 8
    "fresh-orange-juice"       = 15
    "healthy-picks"            = 20
    "berry-yogurt-cup"         = 10
    "strawberry-smoothie"      = 15
    "honey-oat-bar"            = 10
    "veggie-crisps"            = 15
    "morning-espresso-2for1"   = 10
    "oat-flat-white"           = 15
    "slow-coffee-fast-machine" = 20
    "latte-your-way"           = 15
    "coffee-break"             = 15
    "house-roast-of-the-week"  = 20
}

$ffmpeg = (Get-Command $FfmpegPath -ErrorAction SilentlyContinue).Source
if (-not $ffmpeg) {
    throw "ffmpeg not found. Install it or pass -FfmpegPath."
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$fps = 25

foreach ($clip in $clips.GetEnumerator()) {
    $still = Join-Path $PSScriptRoot "media\$($clip.Key).jpg"
    $frames = $clip.Value * $fps
    # Upscale first so the slow zoom does not jitter on whole-pixel steps.
    $filter = "scale=2560:-2:out_range=tv,zoompan=z='1+0.06*on/$frames':x='iw/2-(iw/zoom/2)':y='ih/2-(ih/zoom/2)':d=${frames}:s=1280x720:fps=$fps,format=yuv420p"

    & $ffmpeg -loglevel error -y -i $still -vf $filter -frames:v $frames -c:v libx264 -preset medium -crf 24 -movflags +faststart -an (Join-Path $OutDir "$($clip.Key).mp4")
    if ($LASTEXITCODE -ne 0) {
        throw "ffmpeg failed on $($clip.Key)"
    }
    Copy-Item $still (Join-Path $OutDir "$($clip.Key).jpg") -Force
    Write-Host "$($clip.Key): $($clip.Value)s"
}
