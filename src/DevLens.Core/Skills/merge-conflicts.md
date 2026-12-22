# merge-conflicts | Solve duplicate types and names | حل تعارض الأسماء
1. Compare both versions with devlens_map path/path_b or devlens_read.
2. Same meaning and same members: keep the base one, point the added code at it.
3. Same meaning, different members: extend the base one; list what was added.
4. Different meaning: keep both, isolate the added one in its own namespace or module.
5. Never merge two user, auth or config types silently: ask. Update every user of the type you removed.
