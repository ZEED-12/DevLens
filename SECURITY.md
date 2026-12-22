# Security

## Report a problem
Please do not put the details of a security hole in a public issue. Open an issue that only says you found one, and we will agree on a private way to share it.

## What protects you
- AI changes are proposals. They are written only after you approve them, with a backup.
- An AI started inside DevLens may use DevLens tools only. It gets no file or command tools.
- Analysed programs are read, never run.
- Files that look like secrets are not indexed, and known key formats are hidden from AI answers.
- The optional HTTP bridge listens on this computer only and needs a token.
- Plugins are descriptions, not code. Nothing from a plugin is executed.
- API keys are stored with Windows data protection (DPAPI).

## What to keep in mind
- An online AI receives the code it asks for.
- Secret detection works by patterns and can miss some.
- Building a merged project runs that project's build. The app asks first.
