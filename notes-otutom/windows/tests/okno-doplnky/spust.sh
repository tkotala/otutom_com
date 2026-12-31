# Zkouška okna s doplňky (Git Bash na Asusu, po sestavení aplikace v Debug). Balíčky doplňků jsou v $P/balicky, nejsou v repozitáři.
. /c/Claude-prace/prostredi.sh
export DOTNET_ROOT='C:\Claude-prace\dotnet' DOTNET_CLI_HOME='C:\Claude-prace\home' NUGET_PACKAGES='C:\Claude-prace\nuget' DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_CLI_UI_LANGUAGE=en
P=/c/Claude-prace/tmp/okno-doplnky; cd $P; rm -rf data o; mkdir -p nic
B=${1:-$(dirname $(ls -t /c/Claude-prace/briartk/windows/src/NotesOtuTom.App/bin/Debug/net8.0-windows*/NotesOtuTom.exe | head -1))}
/c/Claude-prace/dotnet/dotnet.exe build hook.csproj -v q -o h "-p:B=$(cygpath -w $B)" 2>&1 | grep -E "error" | sort -u | head
# z <název> <složka balíčků> <vadné 0/1> <úvodní doplněk> <vzhled>
z(){ mkdir -p data/$1 o/$1; LOCALAPPDATA="$(cygpath -w $P/data/$1)" ZK_OUT="$(cygpath -w $P/o/$1)" ZK_BALICKY="$(cygpath -w $P/$2)" ZK_VADNE=$3 ZK_START=$4 ZK_THEME=$5 DOTNET_STARTUP_HOOKS="$(cygpath -w $P/h/hook.dll)" timeout 55 $B/NotesOtuTom.exe > o/$1/vypis.txt 2>&1; echo "== $1 kód $?"; cat o/$1/vypis.txt; }
ZK_NIC=1 z bez nic 0 "" dark
z jeden serial 0 "" dark
z vsechny balicky 0 otutom.serial light
z vadne balicky 1 cizi.program dark
z cesta nic 1 cizi.nekonecno light
