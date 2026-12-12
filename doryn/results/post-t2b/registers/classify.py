"""Classify every failed P plan in `doryn eval --plans` files (validation only) for PATHWAY_NEXT 0.4.

usage: python3 -I classify.py VALIDATION.jsonl TRAIN.jsonl PLANS.json [PLANS.json ...]

A failure is a P example whose masked decode the scorer marked not correct. Its class, first that applies:
  invalid        not schema-valid (the scorer's verdict)
  wrong kind     a reply or a workflow instead of actions
  wrong actions  the action sequence differs from the gold's
  value errors   right actions; some parameter differs. Each differing parameter is one of:
                   separator  the gold value is a separator symbol (a closed set of 8, written by the model)
                   wiring     the gold value is a {{ nodes... }} template
                   pool       a literal the request didn't contain but a training gold plan did
                   garbled    any other literal
                   shape      a parameter missing or added
                 and the plan is counted under its worst: pool or garbled > shape > wiring > separator
  other          right actions and parameters, but not correct (should not happen)
Literal errors (pool or garbled) are split by whether a register (PATHWAY_NEXT 2.6) would have held the value.
"""
import json, sys, collections
sys.path.insert(0, __file__.rsplit('/', 1)[0])
from extract import extract

SEPARATORS = {',', ';', '-', '/', '|', ':', '_', ' '}


def compact(x): return json.dumps(x, ensure_ascii=False, separators=(',', ':'))


def leaves(v):
    if isinstance(v, dict):
        yield compact(v)
        for x in v.values(): yield from leaves(x)
    elif isinstance(v, list):
        yield compact(v)
        for x in v: yield from leaves(x)
    elif not (isinstance(v, str) and '{{' in v):
        yield compact(v)


def pool_of(train):
    pool = set()
    for line in open(train):
        e = json.loads(line)
        if e['category'] != 'P': continue
        for s in json.loads(e['output'])['steps']:
            for v in s.get('params', {}).values(): pool |= set(leaves(v))
    return pool


def register_values(request):
    vals = set()
    for kind, _, _, text in extract(request, True):
        if kind == 'number': vals.add(compact(json.loads(text)))
        elif kind in ('object', 'array'): vals.add(compact(json.loads(text))); vals.add(compact(text))
        else: vals.add(compact(text))
    return vals


def classify(gold, text, valid, pool, request):
    if not valid: return 'invalid', []
    try: plan = json.loads(text)
    except ValueError: return 'invalid', []
    if plan.get('kind') != 'actions': return 'wrong kind', []
    g, p = gold['steps'], plan['steps']
    if [s['action'] for s in g] != [s['action'] for s in p]: return 'wrong actions', []
    errors = []
    in_request = register_values(request)
    for gs, ps in zip(g, p):
        gp, pp = gs.get('params', {}), ps.get('params', {})
        for k in sorted(set(gp) | set(pp)):
            if k not in gp or k not in pp: errors.append(('shape', None)); continue
            gv, pv = gp[k], pp[k]
            if gv == pv: continue
            if isinstance(gv, str) and gv in SEPARATORS: errors.append(('separator', None)); continue
            if isinstance(gv, str) and '{{' in gv: errors.append(('wiring', None)); continue
            if isinstance(gv, dict) and isinstance(pv, dict) and k == 'variables':
                if any(isinstance(x, str) and '{{' in x for x in gv.values()) and \
                   {a: b for a, b in gv.items() if '{{' not in str(b)} == {a: b for a, b in pv.items() if '{{' not in str(b)}:
                    errors.append(('wiring', None)); continue
            if isinstance(gv, list) and isinstance(pv, list) and len(gv) == len(pv):
                # Item by item: a wrong template is wiring; a wrong literal is judged on its own.
                for gi, pi in zip(gv, pv):
                    if gi == pi: continue
                    if isinstance(gi, str) and '{{' in gi: errors.append(('wiring', None)); continue
                    w = compact(pi)
                    errors.append(('pool' if w in pool and w not in in_request else 'garbled', compact(gi) in in_request))
                continue
            literal_items = [x for x in gv if not (isinstance(x, str) and '{{' in x)] if isinstance(gv, list) else None
            covered = compact(gv) in in_request or (literal_items is not None and all(compact(x) in in_request for x in literal_items))
            wrong = [compact(pv)] if not isinstance(pv, list) else [compact(x) for x in pv if x not in (gv if isinstance(gv, list) else [gv])]
            kind = 'pool' if wrong and all(w in pool and w not in in_request for w in wrong) else 'garbled'
            errors.append((kind, covered))
    if not errors: return 'other', []
    order = ['pool', 'garbled', 'shape', 'wiring', 'separator']
    worst = min((e[0] for e in errors), key=order.index)
    return 'value errors: ' + worst, errors


if __name__ == '__main__':
    val, train, files = sys.argv[1], sys.argv[2], sys.argv[3:]
    gold = {}
    for line in open(val):
        e = json.loads(line)
        gold[e['id']] = e
    pool = pool_of(train)
    total = collections.Counter(); out = {}
    for f in files:
        d = json.load(open(f))
        assert d['split'] == 'validation', f
        c = collections.Counter(); lit = collections.Counter(); fam = collections.Counter(); n_p = 0
        for row in d['plans']:
            e = gold[row['id']]
            if e['category'] != 'P': continue
            n_p += 1
            if row['correct']: c['correct'] += 1; continue
            cls, errors = classify(json.loads(e['output']), row['masked'], row['valid'], pool, e['request'])
            c[cls] += 1
            if cls.startswith('value errors: ') and cls.split(': ')[1] in ('pool', 'garbled'):
                fam[e['family']] += 1
                for k, covered in errors:
                    if k in ('pool', 'garbled'): lit[(k, 'register' if covered else 'no register')] += 1
        failed = n_p - c['correct']
        literal = c['value errors: pool'] + c['value errors: garbled']
        out[f.rsplit('/', 1)[-1]] = {'p': n_p, 'failed': failed, 'classes': dict(c), 'literal_plans': literal,
                                     'literal_share_of_failed': round(literal / failed, 3) if failed else None,
                                     'literal_errors': {f'{a}/{b}': n for (a, b), n in lit.items()},
                                     'literal_families': dict(fam.most_common(8))}
        total.update(c)
    failed = sum(v for k, v in total.items() if k != 'correct')
    literal = total['value errors: pool'] + total['value errors: garbled']
    out['all'] = {'classes': dict(total), 'failed': failed, 'literal_plans': literal,
                  'literal_share_of_failed': round(literal / failed, 3) if failed else None}
    print(json.dumps(out, indent=1))
