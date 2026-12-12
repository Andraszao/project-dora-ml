"""Rewrite gold P plans in register form (PATHWAY_NEXT 2.6) and measure bytes. Registers appear only as whole JSON
string values; a number used inside math.eval's expression is passed through `variables` as k."""
import json, re, sys, collections
from decimal import Decimal
sys.path.insert(0, '.')
from extract import extract, view

def compact(x): return json.dumps(x, ensure_ascii=False, separators=(',', ':'))

def tpl(n, text=False): return '{{ inputs.arg%d%s }}' % (n, '_text' if text else '')

def rewrite(plan, regs, uses):
    strings = {r[3]: n for n, r in enumerate(regs) if r[0] in ('string', 'path')}
    jsons = {r[3]: n for n, r in enumerate(regs) if r[0] in ('object', 'array')}
    objs = [(json.loads(r[3]), n) for n, r in enumerate(regs) if r[0] in ('object', 'array')]
    nums = {Decimal(r[3]): n for n, r in enumerate(regs) if r[0] == 'number'}
    numtext = {r[3]: n for n, r in enumerate(regs) if r[0] == 'number'}

    def value(v):
        if isinstance(v, str):
            if v in strings: uses.append(('string', len(v) + 2)); return tpl(strings[v])
            if v in jsons: uses.append(('json_text', len(compact(v)))); return tpl(jsons[v], True)
            return v
        if isinstance(v, (int, float)) and not isinstance(v, bool) and Decimal(str(v)) in nums:
            uses.append(('number', len(str(v)))); return tpl(nums[Decimal(str(v))])
        for o, n in objs:
            if v == o and isinstance(v, (dict, list)): uses.append(('json', len(compact(v)))); return tpl(n)
        if isinstance(v, list): return [value(i) for i in v]
        return v

    for step in plan.get('steps', []):
        p = step.get('params', {})
        for k in list(p):
            if k == 'expr' and isinstance(p[k], str):
                toks = re.findall(r'(?<![0-9.])[0-9]+(?:\.[0-9]+)?(?![0-9.])', p[k])
                hit = [t for t in toks if t in numtext]
                if 'total' in p[k] and len(hit) == 1:
                    p[k] = re.sub(r'(?<![0-9.])' + re.escape(hit[0]) + r'(?![0-9.])', 'k', p[k])
                    p.setdefault('variables', {})['k'] = tpl(numtext[hit[0]])
                    uses.append(('number', len(hit[0])))
                continue
            if k == 'variables': continue
            p[k] = value(p[k])
    return plan

if __name__ == '__main__':
    V = sys.argv[1]
    before = after = req = vw = 0; kinds = collections.Counter(); kb = collections.Counter(); refs = 0; n = 0
    same = 0; examples = []
    for line in open(V):
        e = json.loads(line)
        if e['category'] != 'P': continue
        n += 1
        regs = extract(e['request'], True)
        plan = json.loads(e['output'])
        assert compact(plan) == e['output'], e['id']
        uses = []
        new = compact(rewrite(plan, regs, uses))
        before += len(e['output'].encode()); after += len(new.encode())
        req += len(e['request'].encode()); vw += len(view(e['request'], regs).encode())
        for k, b in uses: kinds[k] += 1; kb[k] += b
        refs += len(uses)
        if len(examples) < 4 and e['family'] in ('sum-scale', 'parse-get', 'concat', 'replace'):
            if not any(x[0] == e['family'] for x in examples):
                examples.append((e['family'], view(e['request'], regs), new))
    print(json.dumps({'P': n, 'plan_bytes_before': before, 'plan_bytes_after': after,
                      'literal_bytes_replaced': sum(kb.values()), 'register_references': refs,
                      'by_kind': {k: {'refs': kinds[k], 'literal_bytes': kb[k]} for k in kinds},
                      'request_bytes': req, 'view_bytes': vw}, indent=1))
    for f, v, p in examples: print(f, '|', v, '\n   ', p)
