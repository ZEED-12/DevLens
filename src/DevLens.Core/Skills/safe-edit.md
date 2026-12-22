# safe-edit | Change code without breaking it | تعديل آمن
1. Read the symbol and its users before changing it.
2. Smallest change that does the job; match the style around it; no unrelated clean-up.
3. Signature changed: update every caller in the same set of proposals.
4. devlens_propose_edit with old_text/new_text for small edits, new_content for new files. Reason: one line for the user.
5. Rejected or stale: read the file again, do not resend the same edit.
