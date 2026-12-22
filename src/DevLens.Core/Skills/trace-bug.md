# trace-bug | Find the cause of a bug | اكتشاف سبب الخلل
1. State the symptom exactly: expected, actual, input. Ask only if it is missing.
2. Find the last correct point and the first wrong point; read just that path.
3. Write 2 or 3 possible causes and look for evidence that rules each out. devlens_changes if it worked before.
4. Fix the cause, not the symptom, with the smallest edit. Check other callers with the same mistake.
5. Report: cause with path:line, the fix, how to confirm. Without a run it is "likely", not "fixed".
