# security-review | Find security holes | فحص الثغرات
1. List entrances: web routes, files, command line, IPC, deserialisers.
2. Follow outside input to: SQL, shell, file paths, HTML, URLs, reflection. Look for a check on the way.
3. Then: login and permission on every route, secrets in code, weak hashing, missing limits, unsafe updates.
4. Report only what has a path from input to harm: where, how it is abused, severity, fix. Separate confirmed from possible.
5. Defensive only: no working exploit for systems the user does not own. Never print secret values.
