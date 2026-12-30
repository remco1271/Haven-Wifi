# Builds publish\HavenWifi.exe: one file, no .NET installation needed on the survey laptop (64-bit Windows 10/11).
dotnet publish "$PSScriptRoot\src\HavenWifi.App" -c Release -r win-x64 --self-contained -o "$PSScriptRoot\publish" `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none
