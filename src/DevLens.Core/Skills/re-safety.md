# re-safety | Check whether a program looks safe | هل البرنامج آمن؟
1. overview: identity, signer details if present, packing or high entropy, URLs, capabilities.
2. For each worrying capability (another process's memory, keyboard capture, startup registry, starting programs, runtime loading) run uses and read the caller. Common harmless reasons: UI, crash reports, updaters.
3. Look for combinations, not single APIs: download + write + run; hook + send; startup key + hidden window.
4. Verdict: no sign of harm found / suspicious / strongly suspicious, with the exact function behind it.
A static check cannot prove safety. Suggest checking the signature and hash with the vendor. Do not help hide, spread or weaponise malware.
