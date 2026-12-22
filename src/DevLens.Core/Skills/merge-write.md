# merge-write | Write the code that joins the parts | كتابة كود الدمج
1. Read DEVLENS_BUILD.md. The user's answers are requirements.
2. Before editing a file read the symbols you touch and everything that uses them (devlens_search name).
3. Order: shared types, then services, then the entry point, then project files. One devlens_propose_edit per file, with the complete change.
4. Keep the base project's style, framework and names. Add no package unless needed. Every new call must match a real signature you have read.
5. Edits depend on each other: say if they must be approved together.
6. Check yourself before finishing: usings/imports, constructors changed -> all callers updated, one entry point, output type, nullability, async.
7. Finish in under 8 lines: what now works, how to try it, what is still limited. You did not build it: do not claim it compiles.
