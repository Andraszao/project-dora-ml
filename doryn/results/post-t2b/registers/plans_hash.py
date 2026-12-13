"""SHA-256 of P examples' gold plans in register form (rewrite.py) and of every P example's view (extract.py), in
split order, joined by newlines: what the C# register form must reproduce (PATHWAY_NEXT 2.6, added 2026-12-13).
rewrite.py maps a literal to a register by value, the last one holding it. Where two registers of a request hold the
same value, that can name another register than the annotation marks, which the C# form follows. Those plans are
listed in "ambiguous" and left out of plans_sha256."""
import json, sys, hashlib
from decimal import Decimal
sys.path.insert(0, '.')
from extract import extract, view
from rewrite import rewrite, compact

def key(r):
    if r[0] == 'number': return ('number', Decimal(r[3]))
    if r[0] in ('object', 'array'): return ('json', r[3])
    return ('string', r[3])

if __name__ == '__main__':
    plans, views, ambiguous = [], [], []
    for line in open(sys.argv[1]):
        e = json.loads(line)
        if e['category'] != 'P': continue
        regs = extract(e['request'], True)
        views.append(view(e['request'], regs))
        keys = [key(r) for r in regs]
        if len(set(keys)) < len(keys): ambiguous.append(e['id']); continue
        plans.append(compact(rewrite(json.loads(e['output']), regs, [])))
    h = lambda xs: hashlib.sha256('\n'.join(xs).encode()).hexdigest()
    print(json.dumps({'P': len(views), 'plans_sha256': h(plans), 'views_sha256': h(views), 'ambiguous': ambiguous}, indent=1))
