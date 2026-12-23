# Changelog

## 2.4.0
- Every copied program is now a project for VS Code: edit, press Ctrl+Shift+B, and your version is built in `build`. The original copy is never changed.
- Web screens inside a program are unpacked and made readable, also when the code is hidden in the start-up snapshot (Chromium apps).
- Recognises Unity, Unity IL2CPP, Unreal, Godot, RPG Maker, GameMaker, Ren'Py, LÖVE, Source, Flutter, Java, Qt, Electron and Chromium apps, and says what can be recovered from each.
- Unity C# is recovered, built and put back in the game. Unencrypted Godot packs are opened.
- A small launcher is followed to the big library that holds the real program.
- **Security:** sign-in and account files that a program keeps in its own folder are no longer copied. If you made a copy with 2.3.0, look inside its `original` folder before you share it.

## 2.3.0
- Reverse engineering copies the whole program with one press: an exact copy that runs, the code of every part, screens (XAML), icons, resources and libraries, and a solution that is built again from that code.
- A part whose recovered code does not build uses its original file, and DevLens says so. A connected AI can explain the program and propose fixes for your approval.
- Small launchers such as `Name.exe` beside `app-1.2.3` folders are followed to the real program.
- Each copy has a `RIGHTS.md` with the owners and licences found. Notices and licence checks are never removed.
- The project tree shows one project that you choose, with everything about it. A second one can be added to compare.
- Fixed: when an AI proposed several changes to one file, only the first could be applied. They are now joined in one proposal.
- Press a project for its options: show file location, copy the path, tree, details, update, build, archive, remove.

## 2.2.1
- Fixed: the build check skipped projects whose project file is inside a folder such as `src`, and still said all was well. It now builds them.
- An AI started inside DevLens can read and save project notes.
- `--try-ai` can test a merge of two real projects (`DEVLENS_TRY_PAIR`).

## 2.2.0
- Light and dark mode. The first start follows Windows.
- 23 skills and 14 rules that a connected AI receives by itself, plus your own.
- Fixed: long AI notes were cut in the build brief.

## 2.1.0
- New look, with the MCP state and AI choice first on Home.
- A supported AI runs inside DevLens with one press.

## 2.0.0
- New project flow: pick parts, coloured tree, AI review, 10 questions, build.
- Native reverse engineering, version comparison, and turning a program into a project.
- Large projects, project memory and fewer tokens over MCP.
