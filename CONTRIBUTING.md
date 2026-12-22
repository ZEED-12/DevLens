# Contributing

1. Open an issue first for anything bigger than a small fix.
2. Fork, make a branch, and keep the change small.
3. Run `dotnet test`. If you changed a screen, run `DevLens.Desktop.exe --shots <folder>` and add a before and after picture.
4. Open a pull request that says what changed and how you checked it.

## Rules that must stay true
- An AI never writes to a user's files without approval in the app.
- An analysed program is never run.
- Source projects are never changed by a merge.
- Numbers in the README come from a test, not a guess.

## Add a skill
Add `src/DevLens.Core/Skills/<name>.md`. First line: `# name | English title | عنوان عربي`. Keep it under 1800 characters and mention only tools that exist; the tests check both. Update `docs/SKILLS.md` too.

## Add interface text
Write it in English in the XAML or code, and add the Arabic in `src/DevLens.Desktop/Loc.cs`.
