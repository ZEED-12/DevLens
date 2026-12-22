# find-feature | Find where something is done | أين يتم هذا الشيء؟
1. devlens_context with the question. If the answer is not shown, check the "Also:" places first.
2. Search the text the user sees (button, error message): it leads to the handler.
3. Follow handler -> service -> storage. Stop when the line that does the work is found.
4. Answer with path:line and one sentence each. Say what you did not verify.
