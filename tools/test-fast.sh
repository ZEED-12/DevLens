#!/bin/bash
# يبني مرة واحدة ثم يشغّل كل الاختبارات على أجزاء بالتوازي
cd "$(dirname "$0")/.." && dotnet build tests/DevLens.Tests -v q --nologo 2>&1 | grep -E "error|rror\(s\)" | sort -u | cut -c1-260 | head -20
T=$(mktemp -d); run(){ dotnet test tests/DevLens.Tests --no-build --nologo --logger "console;verbosity=detailed" --filter "$1" > "$T/$2.txt" 2>&1; }
run "FullyQualifiedName~ComposerTests" a & run "FullyQualifiedName~ReverseTests" b & run "FullyQualifiedName~McpTests" c & run "FullyQualifiedName!~ComposerTests&FullyQualifiedName!~ReverseTests&FullyQualifiedName!~McpTests" d & wait
grep -hE "^  Failed|^   (System|Assert|Expected|at DevLens)|^  Error|quality|^ +(Passed|Failed): |^ (RESULT|HELDOUT|MISS|SPEED)" "$T"/*.txt | cut -c1-300; rm -rf "$T"
