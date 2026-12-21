# Keeps every .NET tool, cache and temporary file inside NewBillingApp/.tools
R="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd -W)"
export DOTNET_ROOT="$R/.tools/dotnet" DOTNET_CLI_HOME="$R/.tools/home" NUGET_PACKAGES="$R/.tools/packages"
export NUGET_HTTP_CACHE_PATH="$R/.tools/http-cache" NUGET_PLUGINS_CACHE_PATH="$R/.tools/plugins-cache" NUGET_SCRATCH="$R/.tools/tmp/nuget"
export REAL_USERPROFILE="${REAL_USERPROFILE:-$USERPROFILE}"
export USERPROFILE="$R/.tools/profile" # NuGet writes a marker file under the profile and has no setting of its own for it
export TEMP="$R/.tools/tmp" TMP="$R/.tools/tmp"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false
export DOTNET_MULTILEVEL_LOOKUP=0 MSBUILDDISABLENODEREUSE=1 UseSharedCompilation=false DOTNET_CLI_UI_LANGUAGE=en
export PATH="$(cygpath -u "$DOTNET_ROOT"):$PATH"
mkdir -p "$USERPROFILE/AppData/Local" "$USERPROFILE/AppData/Roaming" "$DOTNET_CLI_HOME" "$NUGET_PACKAGES" "$TEMP"
