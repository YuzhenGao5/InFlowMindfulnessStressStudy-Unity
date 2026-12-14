# Requires the .NET 9 SDK. Test only the production clock with synthetic inputs.
$ErrorActionPreference = 'Stop'
$clock = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\Assets\MainStudy\Runtime\StudySensorClock.cs')).Path
$tests = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'ClockChecks.cs')).Path
$temp = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path
$leaf = 'InFlowClockTests-' + [guid]::NewGuid().ToString('N')
$dir = Join-Path $temp $leaf
$null = New-Item -ItemType Directory -Path $dir
try {
    $project = Join-Path $dir 'ClockChecks.csproj'
    @"
<Project Sdk="Microsoft.NET.Sdk">
    <PropertyGroup>
        <OutputType>Exe</OutputType>
        <TargetFramework>net9.0</TargetFramework>
        <NuGetAudit>false</NuGetAudit>
    </PropertyGroup>
    <ItemGroup>
        <Compile Include="$([Security.SecurityElement]::Escape($clock))" Link="StudySensorClock.cs" />
        <Compile Include="$([Security.SecurityElement]::Escape($tests))" Link="ClockChecks.cs" />
    </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath $project -Encoding UTF8
    '<configuration><packageSources><clear /></packageSources></configuration>' |
        Set-Content -LiteralPath (Join-Path $dir 'NuGet.Config') -Encoding UTF8
    & dotnet run --configuration Release --project $project
    if ($LASTEXITCODE -ne 0) { throw "Clock checks failed ($LASTEXITCODE)." }
}
finally {
    $target = (Resolve-Path -LiteralPath $dir).Path
    if ($target -eq [IO.Path]::GetFullPath((Join-Path $temp $leaf)) -and
        $leaf -match '^InFlowClockTests-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}
