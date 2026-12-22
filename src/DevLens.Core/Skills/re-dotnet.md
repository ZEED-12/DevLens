# re-dotnet | Read a .NET program as C# | قراءة برنامج .NET كـ C#
1. overview, then functions filter "Main" or "Program" for the entry point.
2. code name=Type.Method for one method, name=Type for the type. Follow calls outwards from Main; skip compiler-generated names (<>c, d__).
3. DI or plugins: search functions for "Configure", "Register", "Add", "Load".
4. Data: look for *Context, *Repository, HttpClient, connection strings (values are redacted: do not try to recover them).
5. Names like a.b.c mean obfuscation: say so, describe behaviour from API calls and strings instead of inventing names.
Offer re-recover-project if the user wants editable source.
