using System.Collections.Concurrent;
using System.Reflection.PortableExecutable;
using System.Text;
using Iced.Intel;

namespace DevLens.ReverseEngineering;

public sealed class NativeFunction
{
    public ulong Va; public int Size; public string Name = ""; public bool Exported; public List<string> Apis = new(), Strings = new(); public HashSet<ulong> Calls = new(); public int CalledBy, Branches, Loops; public ulong Hash;
}

/// <summary>صورة PE/ELF ‏(x86/x64): دوال، استيرادات، نصوص، ومن ينادي من. قراءة فقط، بدون تشغيل.</summary>
public sealed class NativeImage
{
    record Sec(ulong Va, long Size, int Off, int Raw, bool X);
    readonly byte[] _b; readonly List<Sec> _s = new(); public int Bits; public ulong Base, Entry; readonly Dictionary<ulong, string> _imp = new(), _names = new(); readonly HashSet<ulong> _exp = new(); readonly SortedDictionary<ulong, int> _starts = new();
    public Dictionary<ulong, NativeFunction> Funcs = new(); public List<string> Needed = new(); public bool Truncated; const int MaxFuncs = 200_000;
    public IEnumerable<string> ImportNames => _imp.Values.Distinct();
    NativeImage(byte[] b) { _b = b; }

    public static NativeImage? Load(byte[] b, CancellationToken ct = default)
    {
        var n = new NativeImage(b); bool ok;
        try { ok = b.Length > 64 && (b[0] == 'M' && b[1] == 'Z' ? n.Pe() : b[0] == 0x7F && b[1] == 'E' && n.Elf()); } catch (Exception e) when (e is BadImageFormatException or ArgumentException or IndexOutOfRangeException or OverflowException) { return null; }
        if (!ok) return null; n.Analyze(ct); return n;
    }
    int Off(ulong va) { foreach (var s in _s) if (va >= s.Va && va < s.Va + (ulong)s.Raw) return s.Off + (int)(va - s.Va); return -1; }
    bool Code(ulong va) { foreach (var s in _s) if (s.X && va >= s.Va && va < s.Va + (ulong)s.Raw) return true; return false; }
    uint U32(int o) => o >= 0 && o + 4 <= _b.Length ? BitConverter.ToUInt32(_b, o) : 0; ulong U64(int o) => o >= 0 && o + 8 <= _b.Length ? BitConverter.ToUInt64(_b, o) : 0; ushort U16(int o) => o >= 0 && o + 2 <= _b.Length ? BitConverter.ToUInt16(_b, o) : (ushort)0;
    string CStr(int o) { if (o < 0) return ""; int e = o; while (e < _b.Length && _b[e] != 0 && e - o < 300) e++; return Encoding.ASCII.GetString(_b, o, e - o); }

    bool Pe()
    {
        using var pe = new PEReader(new MemoryStream(_b, false)); var h = pe.PEHeaders; if (h.PEHeader == null) return false;
        if (h.CoffHeader.Machine is not (Machine.Amd64 or Machine.I386)) return false; if (h.CorHeader != null && h.CorHeader.Flags.HasFlag(CorFlags.ILOnly)) return false;
        bool x64 = h.PEHeader.Magic == PEMagic.PE32Plus; Bits = x64 ? 64 : 32; Base = h.PEHeader.ImageBase; if (h.PEHeader.AddressOfEntryPoint != 0) Entry = Base + (uint)h.PEHeader.AddressOfEntryPoint;
        foreach (var s in h.SectionHeaders) if (s.PointerToRawData > 0 && s.PointerToRawData < _b.Length) _s.Add(new(Base + (uint)s.VirtualAddress, s.VirtualSize, s.PointerToRawData, Math.Min(s.SizeOfRawData, _b.Length - s.PointerToRawData), s.SectionCharacteristics.HasFlag(SectionCharacteristics.MemExecute)));
        int R(uint rva) => Off(Base + rva);
        void Thunks(uint ilt, uint iat, string dll) { for (int k = 0; k < 8000 && ilt != 0; k++) { int o = R(ilt); if (o < 0) break; o += k * (x64 ? 8 : 4); ulong v = x64 ? U64(o) : U32(o); if (v == 0) break; bool ord = (x64 ? v >> 63 : v >> 31) == 1; _imp[Base + iat + (ulong)(k * (x64 ? 8 : 4))] = dll + "!" + (ord ? "#" + (v & 0xFFFF) : CStr(R((uint)v) + 2)); } }
        var imp = h.PEHeader.ImportTableDirectory; if (imp.Size > 0) for (int o = R((uint)imp.RelativeVirtualAddress), i = 0; o > 0 && i < 1000 && U32(o + 12) != 0; o += 20, i++) { var dll = Path.GetFileNameWithoutExtension(CStr(R(U32(o + 12)))); Needed.Add(dll); Thunks(U32(o) != 0 ? U32(o) : U32(o + 16), U32(o + 16), dll); }
        var del = h.PEHeader.DelayImportTableDirectory; if (del.Size > 0) for (int o = R((uint)del.RelativeVirtualAddress), i = 0; o > 0 && i < 500 && U32(o + 4) != 0; o += 32, i++) { var dll = Path.GetFileNameWithoutExtension(CStr(R(U32(o + 4)))); Needed.Add(dll); Thunks(U32(o + 16), U32(o + 12), dll); }
        var ex = h.PEHeader.ExportTableDirectory;
        if (ex.Size > 0 && R((uint)ex.RelativeVirtualAddress) is > 0 and var eo) { int n = (int)Math.Min(U32(eo + 24), 60000u), f = R(U32(eo + 28)), nm = R(U32(eo + 32)), od = R(U32(eo + 36)); for (int i = 0; i < n && f > 0 && nm > 0 && od > 0; i++) { var va = Base + U32(f + 4 * U16(od + 2 * i)); if (Code(va)) { _names.TryAdd(va, CStr(R(U32(nm + 4 * i)))); _exp.Add(va); _starts.TryAdd(va, 0); } } }
        var pd = h.PEHeader.ExceptionTableDirectory;
        if (x64 && pd.Size > 0) for (int o = R((uint)pd.RelativeVirtualAddress), i = 0; o > 0 && i < pd.Size / 12 && _starts.Count < MaxFuncs; o += 12, i++) { uint a = U32(o), e = U32(o + 4), u = U32(o + 8); if (a == 0 || e <= a) continue; int uo = R(u & ~1u); if (uo > 0 && (_b[uo] >> 3 & 4) != 0) continue; /* امتداد لدالة أخرى */ _starts[Base + a] = (int)(e - a); }
        if (Entry != 0) { _starts.TryAdd(Entry, 0); _names.TryAdd(Entry, "entry_point"); } return true;
    }
    bool Elf()
    {
        bool x64 = _b[4] == 2; if (_b[5] != 1 || U16(18) is not (0x3E or 3)) return false; Bits = x64 ? 64 : 32; Entry = x64 ? U64(24) : U32(24); long sh = x64 ? (long)U64(40) : U32(32); int es = U16(x64 ? 58 : 46), n = U16(x64 ? 60 : 48), si = U16(x64 ? 62 : 50); if (sh <= 0 || sh >= _b.Length) return false;
        var L = new List<(string N, uint T, ulong F, ulong A, long O, long S, int Link, int Ent)>(); long H(int i) => sh + (long)i * es;
        ulong P(long o) => x64 ? U64((int)o) : U32((int)o); int w = x64 ? 8 : 4; long strO = x64 ? (long)U64((int)H(si) + 24) : U32((int)H(si) + 16);
        for (int i = 0; i < n && H(i) + es <= _b.Length; i++) { int o = (int)H(i); L.Add((CStr((int)strO + (int)U32(o)), U32(o + 4), P(o + 8), P(o + 8 + w), (long)P(o + 8 + 2 * w), (long)P(o + 8 + 3 * w), (int)U32(o + 8 + 4 * w), (int)P(x64 ? o + 56 : o + 36))); }
        foreach (var s in L) if ((s.F & 2) != 0 && s.T != 8 && s.O + s.S <= _b.Length && s.S < int.MaxValue) _s.Add(new(s.A, s.S, (int)s.O, (int)s.S, (s.F & 4) != 0));
        string SymN(int link, int i, out ulong v, out int sz, out byte inf, out ushort shn) { var t = L[link]; int o = (int)t.O + i * (x64 ? 24 : 16); if (x64) { inf = _b[o + 4]; shn = U16(o + 6); v = U64(o + 8); sz = (int)U64(o + 16); } else { v = U32(o + 4); sz = (int)U32(o + 8); inf = _b[o + 12]; shn = U16(o + 14); } return CStr((int)L[t.Link].O + (int)U32(o)); }
        for (int k = 0; k < L.Count; k++)
        {
            var s = L[k];
            if (s.T is 2 or 11) for (int i = 1; i < s.S / (x64 ? 24 : 16) && _starts.Count < MaxFuncs; i++) { var nm = SymN(k, i, out var v, out var sz, out var inf, out var shn); if ((inf & 15) == 2 && shn != 0 && v != 0 && Code(v)) { _names.TryAdd(v, nm); _starts[v] = sz; if (s.T == 11) _exp.Add(v); } }
            if (s.T is 4 or 9 && s.Link < L.Count && L[s.Link].T is 2 or 11) { int e = s.T == 4 ? (x64 ? 24 : 12) : x64 ? 16 : 8; for (int i = 0; i < s.S / e; i++) { int o = (int)s.O + i * e; ulong inf = P(o + w); int sy = (int)(x64 ? inf >> 32 : inf >> 8); if (sy > 0) { var nm = SymN(s.Link, sy, out _, out _, out _, out var shn); if (nm != "" && shn == 0) _imp[P(o)] = nm; } } }
            if (s.T == 6) for (int i = 0; i < s.S / (2 * w); i++) { int o = (int)s.O + i * 2 * w; if (P(o) == 1) Needed.Add(CStr((int)L[s.Link].O + (int)P(o + w))); }
        }
        if (Entry != 0) { _starts.TryAdd(Entry, 0); _names.TryAdd(Entry, "entry_point"); } return _s.Any(s => s.X);
    }

    IEnumerable<Instruction> Decode(ulong va, int size)
    {
        int o = Off(va); if (o < 0) yield break; int max = size > 0 ? Math.Min(size, _b.Length - o) : Math.Min(65536, _b.Length - o);
        var d = Iced.Intel.Decoder.Create(Bits, new ByteArrayCodeReader(_b, o, max)); d.IP = va; ulong end = va + (ulong)max, far = va;
        while (d.IP < end)
        {
            d.Decode(out var i); if (i.IsInvalid) yield break; yield return i; if (size > 0) continue;
            if (i.FlowControl is FlowControl.ConditionalBranch or FlowControl.UnconditionalBranch && i.NearBranchTarget > far && i.NearBranchTarget < end && !_starts.ContainsKey(i.NearBranchTarget)) far = i.NearBranchTarget;
            if (i.FlowControl is FlowControl.Return or FlowControl.UnconditionalBranch or FlowControl.IndirectBranch or FlowControl.Interrupt && i.NextIP > far) yield break;
        }
    }
    string? Api(in Instruction i) { if (i.Op0Kind != OpKind.Memory) return null; ulong a = i.IsIPRelativeMemoryOperand ? i.IPRelativeMemoryAddress : i.MemoryBase == Register.None && i.MemoryIndex == Register.None ? i.MemoryDisplacement64 : 0; return a != 0 && _imp.TryGetValue(a, out var n) ? n : null; }
    ulong DataRef(in Instruction i)
    {
        if (i.IsIPRelativeMemoryOperand) return i.IPRelativeMemoryAddress; for (int k = 0; k < i.OpCount; k++) if (i.GetOpKind(k) is OpKind.Immediate32 or OpKind.Immediate32to64 or OpKind.Immediate64) return i.GetImmediate(k); return 0;
    }
    string? Str(ulong va)
    {
        if (va < 0x1000) return null; int o = Off(va); if (o < 0 || Code(va)) return null; if (o > 0 && _b[o - 1] is >= 32 and < 127 && _b[o] != 0 && o + 1 < _b.Length && _b[o + 1] != 0) return null; var sb = new StringBuilder();
        for (int k = o; k < _b.Length && sb.Length < 160 && _b[k] is (>= 32 and < 127) or 9 or 10 or 13; k++) sb.Append((char)_b[k]);
        if (sb.Length < 4) { sb.Clear(); for (int k = o; k + 1 < _b.Length && sb.Length < 160 && _b[k + 1] == 0 && _b[k] is (>= 32 and < 127) or 9 or 10 or 13; k += 2) sb.Append((char)_b[k]); }
        return sb.Length >= 4 ? sb.ToString().Replace("\r", "").Replace("\n", "\\n") : null;
    }

    void Analyze(CancellationToken ct)
    {
        var todo = _starts.ToList(); var thunk = new ConcurrentDictionary<ulong, string>();
        for (int round = 0; round < 12 && todo.Count > 0; round++)
        {
            var found = new ConcurrentBag<NativeFunction>();
            Parallel.ForEach(todo, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, s =>
            {
                var f = new NativeFunction { Va = s.Key, Exported = _exp.Contains(s.Key) }; ulong end = s.Key, hash = 14695981039346656037; int cnt = 0;
                foreach (var i in Decode(s.Key, s.Value))
                {
                    end = i.NextIP; cnt++; hash = (hash ^ (ulong)i.Mnemonic) * 1099511628211;
                    if (i.FlowControl is FlowControl.Call or FlowControl.UnconditionalBranch && i.Op0Kind is OpKind.NearBranch64 or OpKind.NearBranch32) { var t = i.NearBranchTarget; if (i.FlowControl == FlowControl.Call && Code(t)) f.Calls.Add(t); else if (i.FlowControl == FlowControl.UnconditionalBranch && _starts.ContainsKey(t) && t != s.Key) f.Calls.Add(t); }
                    if (i.FlowControl is FlowControl.IndirectCall or FlowControl.IndirectBranch && Api(i) is { } a) { if (cnt == 1 && i.FlowControl == FlowControl.IndirectBranch || cnt == 2 && Bits == 64 && i.FlowControl == FlowControl.IndirectBranch) thunk[s.Key] = a; if (!f.Apis.Contains(a)) f.Apis.Add(a); }
                    if (i.FlowControl == FlowControl.ConditionalBranch) { f.Branches++; if (i.NearBranchTarget < i.IP && i.NearBranchTarget >= s.Key) f.Loops++; }
                    if (f.Strings.Count < 40 && i.FlowControl == FlowControl.Next && DataRef(i) is > 0 and var r && Str(r) is { } st && !f.Strings.Contains(st)) f.Strings.Add(st);
                }
                f.Size = (int)(end - s.Key); f.Hash = hash ^ (ulong)cnt; if (f.Size > 0) found.Add(f);
            });
            foreach (var f in found) Funcs[f.Va] = f;
            todo = found.SelectMany(f => f.Calls).Distinct().Where(t => !_starts.ContainsKey(t) && Inside(t) == null).Select(t => new KeyValuePair<ulong, int>(t, 0)).Take(MaxFuncs - Math.Min(MaxFuncs, _starts.Count)).ToList();
            foreach (var t in todo) _starts.TryAdd(t.Key, 0);
        }
        Truncated = _starts.Count >= MaxFuncs;
        foreach (var f in Funcs.Values) f.Name = _names.TryGetValue(f.Va, out var n) && n != "" ? n : thunk.TryGetValue(f.Va, out var t) ? "j_" + t : $"sub_{f.Va:X}";
        foreach (var f in Funcs.Values) foreach (var c in f.Calls) if (Funcs.TryGetValue(c, out var t)) { t.CalledBy++; if (thunk.TryGetValue(c, out var a) && !f.Apis.Contains(a)) f.Apis.Add(a); }
    }
    ulong[]? _sorted;
    NativeFunction? Inside(ulong va) { if (_sorted == null || _sorted.Length != Funcs.Count) { _sorted = Funcs.Keys.ToArray(); Array.Sort(_sorted); } int i = Array.BinarySearch(_sorted, va); if (i < 0) i = ~i - 1; if (i < 0) return null; var f = Funcs[_sorted[i]]; return va < f.Va + (ulong)f.Size ? f : null; }
    public NativeFunction? Find(string q)
    {
        q = q.Trim(); var h = q.StartsWith("sub_") ? q[4..] : q.StartsWith("0x") ? q[2..] : ""; if (h != "" && ulong.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out var va)) return Inside(va) ?? Inside(va + Base);
        return Funcs.Values.FirstOrDefault(f => f.Name == q) ?? Funcs.Values.Where(f => f.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).MinBy(f => f.Name.Length);
    }
    public IEnumerable<NativeFunction> Callers(NativeFunction f) => Funcs.Values.Where(x => x.Calls.Contains(f.Va));
    string Name(ulong va) => Funcs.TryGetValue(va, out var f) ? f.Name : _names.GetValueOrDefault(va) ?? $"0x{va:X}";

    /// <summary>flow: المهم فقط (نداءات، نصوص، مقارنات، قفزات). asm: كل التعليمات.</summary>
    public string Render(NativeFunction f, bool asm, int maxLines = 400)
    {
        var sb = new StringBuilder($"{f.Name}: ; 0x{f.Va:X} {f.Size} bytes, called by {f.CalledBy}{(f.Loops > 0 ? $", {f.Loops} loop(s)" : "")}{(f.Exported ? ", exported" : "")}\n"); int n = 0; var fm = new NasmFormatter(); fm.Options.HexPrefix = "0x"; fm.Options.HexSuffix = ""; var o = new StringOutput(); string? cmp = null;
        var targets = new HashSet<ulong>(); var list = Decode(f.Va, f.Size).ToList(); foreach (var i in list) if (i.FlowControl is FlowControl.ConditionalBranch or FlowControl.UnconditionalBranch && i.NearBranchTarget >= f.Va && i.NearBranchTarget < f.Va + (ulong)f.Size) targets.Add(i.NearBranchTarget);
        foreach (var i in list)
        {
            if (n >= maxLines) { sb.AppendLine($"  ; … +{list.Count(x => x.IP >= i.IP)} instructions"); break; }
            string T(ulong t) => t >= f.Va && t < f.Va + (ulong)f.Size ? "@" + (t - f.Va).ToString("x") : Name(t); if (targets.Contains(i.IP)) { sb.AppendLine($" @{i.IP - f.Va:x}"); n++; }
            string text() { fm.Format(i, o); return o.ToStringAndReset(); } var s = i.FlowControl == FlowControl.Next && DataRef(i) is > 0 and var r ? Str(r) : null; string? line = null;
            switch (i.FlowControl)
            {
                case FlowControl.Call: line = "call " + T(i.NearBranchTarget); break; case FlowControl.IndirectCall: line = "call " + (Api(i) ?? (asm ? text()[5..] : "[ptr]")); break;
                case FlowControl.IndirectBranch: line = "jmp " + (Api(i) ?? "[table]"); break; case FlowControl.UnconditionalBranch: line = "jmp " + T(i.NearBranchTarget); break; case FlowControl.Return: line = "ret"; break;
                case FlowControl.ConditionalBranch: line = (asm || cmp == null ? "" : "if " + cmp + " ") + i.Mnemonic.ToString().ToLowerInvariant() + " " + T(i.NearBranchTarget); break;
                default: if (i.Mnemonic is Mnemonic.Cmp or Mnemonic.Test) cmp = text(); line = asm ? text() + (s != null ? $"  ; \"{s}\"" : "") : s != null ? $"\"{s}\"" : null; break;
            }
            if (line != null) { sb.Append("  ").AppendLine(line); n++; }
        }
        return sb.ToString();
    }
}
