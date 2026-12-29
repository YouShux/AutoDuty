param(
  [string]$Version = "",
  [string]$Configuration = "Release",
  [string]$Project = "AutoDuty/AutoDuty.csproj"
)

Write-Host "Building AutoDuty $Configuration"
$buildArgs = @("build", "--configuration", $Configuration, $Project)
if (-not [string]::IsNullOrWhiteSpace($Version)) {
  Write-Host "Version: $Version"
  $buildArgs += "-p:Version=$Version"
}

dotnet @buildArgs

if ($LASTEXITCODE -ne 0) {
  Write-Error "dotnet build failed."
  exit $LASTEXITCODE
}

Write-Host "Build succeeded."
