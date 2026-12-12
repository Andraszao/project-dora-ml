import json, collections, sys
sys.path.insert(0, '.')
from extract import extract
from rewrite import rewrite
TYPES = {'text': 'string', 'find': 'string', 'with': 'string', 'cron': 'string', 'path': 'string', 'separator': 'string',
         'expr': 'string', 'after': 'string', 'indent': 'boolean', 'a': 'object', 'b': 'object', 'value': 'any',
         'values': 'array', 'parts': 'array', 'variables': 'object'}
V = sys.argv[1]
cand = collections.Counter(); where = collections.Counter()
for line in open(V):
    e = json.loads(line)
    if e['category'] != 'P': continue
    regs = extract(e['request'], True)
    plan = rewrite(json.loads(e['output']), regs, [])
    kinds = [r[0] for r in regs]
    def ok(ptype, item=False):
        c = 0
        for k in kinds:
            if item or ptype == 'any': c += 1 + (k in ('object', 'array'))  # argN and, for JSON, argN_text
            elif ptype == 'string': c += k in ('string', 'path', 'object', 'array')
            elif ptype == 'object': c += k == 'object'
            elif ptype == 'array': c += k == 'array'
        return c
    for s in plan['steps']:
        for p, v in s['params'].items():
            t = TYPES[p]
            if p == 'variables':
                for vv in v.values():
                    if isinstance(vv, str) and vv.startswith('{{ inputs.'): cand[ok('any', True)] += 1; where['variables'] += 1
            elif isinstance(v, str) and v.startswith('{{ inputs.'): cand[ok(t)] += 1; where[t] += 1
            elif isinstance(v, list):
                for it in v:
                    if isinstance(it, str) and it.startswith('{{ inputs.'): cand[ok(t, True)] += 1; where['array item'] += 1
tot = sum(cand.values())
print('references', tot, 'by position', dict(where))
print('type-compatible register choices at a reference:', dict(sorted(cand.items())))
print('exactly one choice: %d (%.1f%%)' % (cand[1], 100 * cand[1] / tot))
