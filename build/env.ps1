# Keeps every .NET tool, cache and temporary file inside NewBillingApp\.tools
$R = Split-Path -Parent $PSScriptRoot
$env:DOTNET_ROOT = "$R\.tools\dotnet"; $env:DOTNET_CLI_HOME = "$R\.tools\home"; $env:NUGET_PACKAGES = "$R\.tools\packages"
$env:NUGET_HTTP_CACHE_PATH = "$R\.tools\http-cache"; $env:NUGET_PLUGINS_CACHE_PATH = "$R\.tools\plugins-cache"; $env:NUGET_SCRATCH = "$R\.tools\tmp\nuget"
$env:USERPROFILE = "$R\.tools\profile" # NuGet writes a marker file under the profile and has no setting of its own for it
$env:TEMP = "$R\.tools\tmp"; $env:TMP = $env:TEMP
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'; $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'; $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$env:MSBUILDDISABLENODEREUSE = '1'; $env:UseSharedCompilation = 'false'; $env:DOTNET_CLI_UI_LANGUAGE = 'en'
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
New-Item -ItemType Directory -Force "$env:USERPROFILE\AppData\Local", "$env:USERPROFILE\AppData\Roaming", $env:DOTNET_CLI_HOME, $env:NUGET_PACKAGES, $env:TEMP | Out-Null
