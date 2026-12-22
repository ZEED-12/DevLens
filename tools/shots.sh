#!/bin/bash
# لقطات للواجهة ببيانات تجريبية معزولة: tools/shots.sh <outDir>
cd "$(dirname "$0")/.." && O="$1"; mkdir -p "$O/data" "$O/img"; dotnet build src/DevLens.Desktop -v q --nologo 2>&1 | grep -E "error|rror\(s\)" | sort -u | cut -c1-280 | head
DEVLENS_DATA="$(cygpath -w "$O/data")" timeout ${2:-70} src/DevLens.Desktop/bin/Debug/net8.0-windows/DevLens.Desktop.exe --shots "$(cygpath -w "$O/img")"; echo "exit $?"
grep -vE "shot " "$O/img/progress.txt" | cut -c1-900 | head -40; tail -1 "$O/img/progress.txt"; head -c 1500 "$O/img/error.txt" 2>/dev/null
