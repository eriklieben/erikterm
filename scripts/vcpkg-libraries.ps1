# Installs the native libraries erikterm loads on Windows (SDL3, FreeType, HarfBuzz) with the runner's vcpkg, for the
# Windows jobs of build.yml and build-binaries.yml. vcpkg keeps what it built in $env:VCPKG_DEFAULT_BINARY_CACHE, so
# an attempt after a failed one only builds what is still missing.
#
# vcpkg downloads each library's source, and a server can refuse for a while: freedesktop.org answers 429 for
# FreeType when several jobs ask at once. So a failed install is tried again after a wait (about 30 s, 60 s, 120 s).
#
#   scripts/vcpkg-libraries.ps1 [-Attempts 4] [-WaitSeconds 30]
param([int]$Attempts = 4, [int]$WaitSeconds = 30)

if (-not $env:VCPKG_INSTALLATION_ROOT) { Write-Error 'VCPKG_INSTALLATION_ROOT is not set'; exit 2 }
if ($env:VCPKG_DEFAULT_BINARY_CACHE) { New-Item -ItemType Directory -Force $env:VCPKG_DEFAULT_BINARY_CACHE | Out-Null }

for ($attempt = 1; ; $attempt++) {
    & "$env:VCPKG_INSTALLATION_ROOT\vcpkg.exe" install sdl3 freetype harfbuzz --triplet x64-windows --clean-after-build
    $code = $LASTEXITCODE
    if ($code -eq 0) { exit 0 }
    if ($attempt -ge $Attempts) {
        Write-Host "::error::vcpkg install failed $Attempts times (exit code $code)"
        exit $code
    }
    # Jobs that started together don't all come back at the same moment.
    $wait = $WaitSeconds * [math]::Pow(2, $attempt - 1) + (Get-Random -Minimum 0 -Maximum ($WaitSeconds + 1))
    Write-Host "::warning::vcpkg install failed (attempt $attempt of $Attempts, exit code $code); trying again in $wait s"
    Start-Sleep -Seconds $wait
}
