# merge-packages | Settle package versions | توحيد إصدارات المكتبات
1. List packages from both project files. Same package: take the newer one unless the major version differs.
2. Different major: search usages of the older API; decide by the smaller change and say which calls break.
3. Two libraries for one job (two JSON, two loggers): keep the base project's one if the added code uses little.
4. Frameworks differ: raise the lower target only if the code allows it.
5. Do not guess that a version exists or is safe: say it needs checking.
