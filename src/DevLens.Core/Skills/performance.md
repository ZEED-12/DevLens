# performance | Find what makes it slow | لماذا البرنامج بطيء؟
1. Ask what is slow and how much data. Find that path only.
2. Look for: queries inside loops, repeated reads, work on the UI thread, quadratic loops, loading everything to use a little, missing index or cache.
3. Rank by calls x cost per call. Fix the top one first.
4. Say how to measure before and after. Give no speed-up number without a measurement.
