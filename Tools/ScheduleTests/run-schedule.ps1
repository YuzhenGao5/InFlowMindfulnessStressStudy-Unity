# Run from the project root with .\Tools\ScheduleTests\run-schedule.ps1 (requires the .NET 9 SDK).
$ErrorActionPreference = 'Stop'
$runtime = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\Assets\MainStudy\Runtime')).Path
$temp = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path
$leaf = 'InFlowScheduleTests-' + [guid]::NewGuid().ToString('N')
$dir = Join-Path $temp $leaf
$null = New-Item -ItemType Directory -Path $dir
try {
    foreach ($file in 'MainStudySchedule.cs', 'MainStudyLog.cs', 'MainStudyProgress.cs', 'StudyTms.cs') {
        Copy-Item -LiteralPath (Join-Path $runtime $file) -Destination $dir
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'ScheduleChecks.cs') -Destination $dir
    $project = Join-Path $dir 'ScheduleChecks.csproj'
    @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <NuGetAudit>false</NuGetAudit>
    <NoWarn>$(NoWarn);CS0649</NoWarn>
  </PropertyGroup>
</Project>
'@ | Set-Content -LiteralPath $project -Encoding UTF8
    '<configuration><packageSources><clear /></packageSources></configuration>' |
        Set-Content -LiteralPath (Join-Path $dir 'NuGet.Config') -Encoding UTF8
    & dotnet run --configuration Release --project $project
    if ($LASTEXITCODE -ne 0) { throw "Schedule checks failed ($LASTEXITCODE)." }
}
finally {
    $target = (Resolve-Path -LiteralPath $dir).Path
    if ($target -eq [IO.Path]::GetFullPath((Join-Path $temp $leaf)) -and
        $leaf -match '^InFlowScheduleTests-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}
