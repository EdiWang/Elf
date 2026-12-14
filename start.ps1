param(
    [switch]$Watch
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src/Elf.App/Elf.App.csproj'

Push-Location $PSScriptRoot
try {
    if ($Watch) {
        dotnet watch --project $project run --launch-profile https
    }
    else {
        dotnet run --project $project --launch-profile https
    }
    exit $LASTEXITCODE
}
finally {
    Pop-Location
}
