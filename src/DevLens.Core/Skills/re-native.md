# re-native | Read a native C/C++ program | قراءة برنامج C أو C++ أصلي
1. overview, then functions; sort your attention by callers and by imports used.
2. code gives a summary (calls, strings, branches). Use asm only for a short part where the summary is ambiguous, such as a comparison or a crypto loop.
3. Work backwards: string or API -> uses -> function -> its callers.
4. Name functions yourself as "sub_X (probably SaveSettings)" and give the evidence once.
5. Loops with xor/shift/constant tables suggest encoding, hashing or crypto: match the constants before naming an algorithm.
This is not decompiled C. Never present pseudo-code as the original source.
