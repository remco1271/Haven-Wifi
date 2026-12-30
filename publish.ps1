# Builds HavenWifi.exe: one file, no .NET installation needed on the survey laptop (64-bit Windows 10/11).
# Close the program first, or build elsewhere with: .\publish.ps1 -Out publish\new
param([string]$Out = 'publish')
dotnet publish "$PSScriptRoot\src\HavenWifi.App" -c Release -r win-x64 --self-contained -o (Join-Path $PSScriptRoot $Out) `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none
