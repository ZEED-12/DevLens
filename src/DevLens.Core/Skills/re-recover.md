# re-recover | Turn a program back into a project | تحويل برنامج إلى مشروع
1. Confirm the user owns it or may study it. Never remove copyright notices, licence files, or licence and activation checks.
2. The user presses "Copy the whole program" in DevLens. The folder "original" is an exact copy; the other folders are recovered code: .NET gives C#, Electron gives JavaScript, native gives annotated asm only.
3. In the new project read BINARY.md, RIGHTS.md and PROBLEMS.md, then devlens_outline.
4. Fix build errors first, one small devlens_propose_edit each. Change syntax the decompiler got wrong, never behaviour.
5. Typical causes: compiler-generated names, a private setter used by generated code (make it internal), casts on boxed structs, duplicate generated members.
6. After approval the user presses the project and chooses "Build it". Do not say it builds before that.
7. Then rename and tidy one area at a time. State clearly what cannot be recovered: comments, local names, native source.
