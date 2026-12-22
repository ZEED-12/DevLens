# merge-review | Review how projects will join | مراجعة دمج المشاريع
1. devlens_build once, then read only: both entry points, the types that appear in both, and the one or two files where the added part must be called.
2. Check in order: does it start (entry point, output type)? Is the added part actually reachable? Shared types and state (one user store, one config)? Package versions? Licences? Security (login checked, no identity taken from the caller)?
3. changes: only what is needed for the user's idea to work. Max 8. Each note = problem + exact fix, under 600 characters. Use the final paths shown by devlens_build.
4. questions: only those whose answer changes the code (web or console, private or public, stored or not). Do not repeat what DevLens already asks: idea, folder, duplicate types, versions, entry point, dependencies.
5. note: 2 or 3 sentences: what fits, the biggest risk.
Send all three in one devlens_build call. Finish with one sentence: the app shows the details.
