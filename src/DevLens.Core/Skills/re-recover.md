# re-recover | Turn a program back into a project | تحويل برنامج إلى مشروع
1. Confirm the user owns it or may study it; keep licence notices.
2. The user presses "Turn it into a project" in DevLens. .NET gives C#; native gives annotated asm only.
3. In the new project: devlens_outline, find the project file, list missing packages and resources.
4. Fix build blockers first (references, target framework, compiler-generated names), one small devlens_propose_edit each.
5. Then rename and tidy one area at a time. State clearly what cannot be recovered: comments, local names, native source.
