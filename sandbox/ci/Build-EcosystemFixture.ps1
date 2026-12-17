param(
    [Parameter(Mandatory)]
    [string] $Path
)

$ErrorActionPreference = "Stop"
$containerRuntime = $env:CONTAINER_RUNTIME
if ([string]::IsNullOrWhiteSpace($containerRuntime)) {
    $containerRuntime = if (Get-Command docker -ErrorAction SilentlyContinue) {
        "docker"
    }
    elseif (Get-Command podman -ErrorAction SilentlyContinue) {
        "podman"
    }
    else {
        throw "Docker or Podman is required to prepare ecosystem fixtures."
    }
}

$runtime = Get-Command $containerRuntime -ErrorAction Stop
$maxAttempts = 3
for ($attempt = 1; $attempt -le $maxAttempts; $attempt++) {
    & $runtime.Source build `
        --platform linux/amd64 `
        --target export `
        --output "type=local,dest=$Path" `
        $Path
    if ($LASTEXITCODE -eq 0) { return }
    if ($attempt -lt $maxAttempts) {
        Write-Warning "Ecosystem fixture preparation failed (attempt $attempt/$maxAttempts). Retrying."
        Start-Sleep -Seconds (30 * $attempt)
    }
}
throw "Ecosystem fixture preparation failed."
