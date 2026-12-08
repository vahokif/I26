#!/usr/bin/env python3
"""ARM64 code that loses a System.Numerics vector's upper lanes across a call.

AAPCS64 has a callee keep only the low 64 bits of v8-v15. .NET 8's ARM64 code (the JIT, and crossgen2 for ReadyToRun) keeps
a Vector3/Vector4 there across a call and does not always copy the upper half out and back, so z and w come back as whatever
the callee left: on Apple silicon MissionWorld.GroundedPosition put every structure at z 0. This reads the disassembly and
lists the methods where an upper half written before a call is read after it without being restored.

    tools/arm64-vector-check.py DISASM.txt [...]      exit 1 if any method is listed
    tools/arm64-vector-check.py --crossgen BINDIR     compile BINDIR's I76 assemblies for linux-arm64 and osx-arm64 first (below)

DISASM.txt is crossgen2's listing of the ARM64 ReadyToRun code (any host can make it), e.g. for osx-arm64 or linux-arm64:

    crossgen2 I76.Sim.dll -o /tmp/I76.Sim.dll -r "$DOTNET_ROOT/shared/Microsoft.NETCore.App/8.0.*/*.dll" -r "bin/*.dll" \
        --targetos osx --targetarch arm64 -O --parallelism 1 \
        --codegenopt JitDisasm='*' --codegenopt JitStdOutFile=/tmp/I76.Sim.txt

or the JIT's on an ARM64 machine (DOTNET_TieredCompilation=0 DOTNET_ReadyToRun=0 DOTNET_JitDisasm='*' DOTNET_JitStdOutFile=...,
with every method compiled). The check follows each method's blocks; throw helpers end a path, and the GC write barriers and
static-base helpers, which leave the vector registers alone, are not counted as calls.

--crossgen BINDIR (tools/release.sh) makes the listings itself with the crossgen2 in $I26Crossgen2Dir (the flake's): each I76
assembly in BINDIR (IL, e.g. game/.godot/mono/temp/bin/ExportRelease) for linux-arm64 and osx-arm64 as the release compiles it,
and for linux-arm64 again with the other assemblies and the framework in its version bubble, which inlines across assemblies as
the tier-1 JIT does when it compiles a hot ReadyToRun method again. The framework referenced is NuGet's linux-arm64 runtime pack
of $RuntimeFrameworkVersion if it is there, else the SDK's own.
"""
import concurrent.futures, glob, os, re, subprocess, sys, tempfile

LISTING = re.compile(r"^; Assembly listing for method (.+?) \((\w+)\)")
LABEL = re.compile(r"^(G_M\d+_IG\d+):")
REG = re.compile(r"\b([vqsdhb])(8|9|1[0-5])((?:\.(?:16b|8h|4s|2d|2s|4h|8b|s\[[0-3]\]|d\[[01]\]|h\[\d\]|b\[\d+\]))?)(?![\w\[])")
BRANCH = re.compile(r"^(b|b\.\w+|cbz|cbnz|tbz|tbnz)$")
NO_RETURN = re.compile(r"CORINFO_HELP_(THROW\w*|RNGCHKFAIL|OVERFLOW|FAIL_FAST|VERIFICATION|SEC_UNMGDCODE_EXCPT|THROWDIVZERO|THROWNULLREF)|ThrowHelper|:Throw\w*\(")
VECTOR_SAFE = re.compile(r"CORINFO_HELP_(CHECKED_)?ASSIGN_(REF|BYREF)|CORINFO_HELP_BULK_WRITEBARRIER|CORINFO_HELP_GETSHARED_\w*STATIC_BASE\w*|CORINFO_HELP_CLASSINIT_SHARED_DYNAMICCLASS|CORINFO_HELP_POLL_GC|CORINFO_HELP_STOP_FOR_GC")
STORE_OPS = ("str", "stp", "st1", "stur", "stnp")

def lanes(kind, suf):
    """'upper' if the operand touches lanes beyond the low 64 bits, else 'low'"""
    if kind == "q" or suf in (".16b", ".8h", ".4s", ".2d", ".s[2]", ".s[3]", ".d[1]"): return "upper"
    if re.match(r"\.h\[[4-7]\]$|\.b\[(?:[89]|1[0-5])\]$", suf or ""): return "upper"
    return "low"

def parse(body):
    blocks, order, cur = {}, [], None
    for line in body:
        m = LABEL.match(line)
        if m:
            cur = m.group(1); blocks[cur] = []; order.append(cur); continue
        code = line.split(";")[0].rstrip()
        if cur and code.strip() and not code.lstrip().startswith(("G_M", "RWD")):
            blocks[cur].append(code.strip())
    return blocks, order

CELL = re.compile(r"^adrp\s+x12, \[HIGH RELOC #(\w+)\]")

def x12_cell(insns, idx):
    """the indirection cell a `blr x12` at idx loaded x12 from, if it is in sight"""
    for p in reversed(insns[max(0, idx - 4):idx]):
        m = CELL.match(p)
        if m: return m.group(1)
    return None

def barrier_cells(blocks):
    """ReadyToRun calls its GC write barriers through x12, with the address and value in x14/x15 (x13/x14 for the byref one).
    A struct copy calls the byref one twice in a row, the second with no x14/x15 in sight, so a cell seen once with them is a
    barrier wherever the method calls it."""
    cells = set()
    for insns in blocks.values():
        for idx, ins in enumerate(insns):
            if ins.partition(" ")[0] == "blr" and ins.partition(" ")[2].strip() == "x12" \
                    and any(re.search(r"\bx1[45]\b", p) for p in insns[max(0, idx - 8):idx]):
                cells.add(x12_cell(insns, idx))
    return cells

def transfer(insns, state, report=None, barriers=frozenset()):
    """state: (data, lost). data: registers whose upper half holds written data; lost: those whose upper data a call clobbered."""
    data, lost = set(state[0]), set(state[1])
    for idx, ins in enumerate(insns):
        op, _, rest = ins.partition(" ")
        if op.startswith("brk"): return None
        if op in ("bl", "blr"):
            if NO_RETURN.search(rest): return None                    # the path ends here
            barrier = rest.strip() == "x12" and (any(re.search(r"\bx1[45]\b", p) for p in insns[max(0, idx - 8):idx])
                                                 or (x12_cell(insns, idx) or "?") in barriers)   # (barrier_cells)
            if VECTOR_SAFE.search(rest) or barrier: continue
            lost |= {r for r in data if 8 <= r <= 15}; continue
        if op in ("ret", "br"): return None
        operands = [o.strip() for o in rest.split(",")]
        ndest = 2 if op in ("ldp", "ldnp") else (0 if op.startswith(STORE_OPS) or op in ("cmp", "fcmp", "tst", "cbz", "cbnz", "tbz", "tbnz") else 1)
        reads, writes = [], []
        for pos, o in enumerate(operands):
            for kind, n, suf in REG.findall(o):
                (writes if pos < ndest else reads).append((int(n), kind, suf, lanes(kind, suf)))
        for r, kind, suf, w in reads:
            if w == "upper" and r in lost:
                if report is not None: report.append((r, idx, ins))
                lost.discard(r)
        for r, kind, suf, w in writes:
            lane_insert = op in ("ins", "mov", "ld1") and suf.startswith((".s[", ".d[", ".h[", ".b["))
            if w == "upper": data.add(r); lost.discard(r)              # full write, or upper lanes written (a restore too)
            elif lane_insert: pass                                     # a low-lane insert keeps the upper half as it was
            else: data.discard(r); lost.discard(r)                     # scalar write: the upper half is zero
    return (data, lost)

def succ(block, insns, nxt):
    if not insns: return [nxt] if nxt else []
    op, _, rest = insns[-1].partition(" ")
    targets = re.findall(r"G_M\d+_IG\d+", rest) if BRANCH.match(op) else []
    if op in ("ret", "br") or op.startswith("brk") or (op in ("bl", "blr") and NO_RETURN.search(rest)): return targets
    if op == "b": return targets
    return targets + ([nxt] if nxt else [])

def analyse(body):
    blocks, order = parse(body)
    if not order: return []
    nexts = {b: (order[i + 1] if i + 1 < len(order) else None) for i, b in enumerate(order)}
    inn = {b: (set(), set()) for b in order}
    barriers = barrier_cells(blocks)
    work = list(order)
    while work:
        b = work.pop(0)
        out = transfer(blocks[b], inn[b], barriers=barriers)
        if out is None: continue
        for s in succ(b, blocks[b], nexts[b]):
            if s in inn and not (out[0] <= inn[s][0] and out[1] <= inn[s][1]):
                inn[s] = (inn[s][0] | out[0], inn[s][1] | out[1])
                if s not in work: work.append(s)
    hits = []
    for b in order:
        rep = []
        transfer(blocks[b], inn[b], rep, barriers)
        hits += [(b, r, i, ins) for r, i, ins in rep]
    return hits

ASSEMBLIES = ("Formats", "Sim", "Net", "Server", "Editor", "Game")

def crossgen(bindir, out):
    """the listings of BINDIR's assemblies (see the top); returns their paths"""
    cg = os.path.join(os.environ.get("I26Crossgen2Dir", ""), "crossgen2")
    if not os.access(cg, os.X_OK): sys.exit("--crossgen: no crossgen2 in $I26Crossgen2Dir (the flake's devShell sets it)")
    pkgs = os.environ.get("NUGET_PACKAGES") or os.path.expanduser("~/.nuget/packages")
    ver = os.environ.get("RuntimeFrameworkVersion", "")
    fw = glob.glob(f"{pkgs}/microsoft.netcore.app.runtime.linux-arm64/{ver or '8.0.*'}/runtimes/linux-arm64/lib/net8.0")
    fw = fw or glob.glob(os.path.join(os.environ.get("DOTNET_ROOT", ""), "shared/Microsoft.NETCore.App/8.0.*"))
    if not fw: sys.exit("--crossgen: no .NET 8 framework assemblies found")
    fw = sorted(fw)[-1]
    dlls = [os.path.join(bindir, f"I76.{a}.dll") for a in ASSEMBLIES]
    for d in dlls:
        if not os.path.isfile(d): sys.exit(f"--crossgen: no {d}")
    jobs = []
    for d in dlls:
        for os_, bubble in (("linux", False), ("osx", False), ("linux", True)):
            tag = f"{os.path.basename(d)[:-4]}.{os_}{'.bubble' if bubble else ''}"
            cmd = [cg, d, "-o", os.path.join(out, tag + ".dll"), "-r", f"{fw}/*.dll", "-r", f"{bindir}/*.dll",
                   "--targetos", os_, "--targetarch", "arm64", "-O", "--parallelism", "1",
                   "--codegenopt", "JitDisasm=*", "--codegenopt", f"JitStdOutFile={os.path.join(out, tag + '.txt')}"]
            if bubble: cmd += ["--inputbubble", "--inputbubbleref", f"{fw}/*.dll"] + [a for x in dlls for a in ("--inputbubbleref", x)]
            jobs.append((tag, cmd))
    def run(job):
        tag, cmd = job
        r = subprocess.run(["nice", "-n", "19"] + cmd, capture_output=True, text=True)
        if r.returncode: sys.exit(f"crossgen2 failed for {tag}:\n{r.stdout[-2000:]}{r.stderr[-2000:]}")
        return os.path.join(out, tag + ".txt")
    with concurrent.futures.ThreadPoolExecutor(max(1, min(6, (os.cpu_count() or 2) // 2))) as ex:
        return list(ex.map(run, jobs))

def main(paths):
    if paths[0] == "--crossgen":
        if len(paths) != 2: sys.exit(__doc__)
        with tempfile.TemporaryDirectory(prefix="arm64-vector-check.") as out:
            return check(crossgen(paths[1], out))
    return check(paths)

def check(paths):
    methods, seen, flagged = [], set(), 0
    for path in paths:
        name, lines = None, []
        for line in open(path, errors="replace"):
            m = LISTING.match(line)
            if m:
                if name: methods.append((name, lines, path))
                name, lines = m.group(1), []
            elif name is not None:
                lines.append(line.rstrip("\n"))
        if name: methods.append((name, lines, path))
    for name, lines, path in methods:
        if (name, tuple(lines)) in seen: continue   # the same code in several listings, checked once
        seen.add((name, tuple(lines)))
        hits = analyse(lines)
        if not hits: continue
        flagged += 1
        print(f"== {name}   ({os.path.splitext(os.path.basename(path))[0]})")
        for b, r, i, ins in hits[:4]: print(f"   v{r} read after a call that did not keep its upper half, {b}+{i}: {ins}")
    print(f"{flagged} of {len(seen)} methods' code flagged", file=sys.stderr)
    return 1 if flagged else 0

if __name__ == "__main__":
    if len(sys.argv) < 2: sys.exit(__doc__)
    sys.exit(main(sys.argv[1:]))
