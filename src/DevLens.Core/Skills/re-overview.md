# re-overview | Understand an unknown program | فهم برنامج مجهول
1. devlens_binary view=overview. Note type (.NET, native, bundle, Electron), protections, capabilities, URLs.
2. view=functions without a filter, then code for the 3-5 most connected functions. Do not read everything.
3. For each capability that matters: view=uses name=<API> to see who calls it, then read that function. An import alone is not behaviour.
4. view=strings with topic words (http, update, error, key, .ini) to connect strings to functions.
5. Switch skill when the type is clear: re-dotnet, re-native or re-electron.
Report: what it does (2 sentences), main parts with function names, technologies, risks, unknowns. Tag each claim: confirmed (seen in code), strong sign, guess. Never state runtime behaviour as fact: the file was not run. Plain text, no tables.
